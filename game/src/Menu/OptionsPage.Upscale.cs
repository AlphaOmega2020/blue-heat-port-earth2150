using Earth2150.Core;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// "Texturen hochskalieren" in Optionen › Grafik (see <see cref="TextureUpscale"/>): the choice Aus / waifu2x
/// (empfohlen) / Real-ESRGAN / RealSR, and below it one block per method with its one-time steps, progress and cancel, shared
/// with every other options page (also the pause menu's) through <see cref="TextureUpscaler.Shared"/>: without the tool
/// a download button, without a conversion a convert button. A method can be chosen once something of it is converted;
/// the choice applies at once, also in a running game (<see cref="TextureSwitch"/> shows „Texturen werden geladen …“
/// while it prepares the textures). Debug: <c>--menu-upscale=METHOD</c> (waifu2x, realesrgan or realsr; other values
/// mean Real-ESRGAN) presses that method's button when the page opens.
/// </summary>
public partial class OptionsPage
{
    /// <summary>The choice's order on the page: waifu2x is recommended, so it comes right after Aus.</summary>
    private static readonly UpscaleMethod[] UpscaleChoices = [UpscaleMethod.Off, UpscaleMethod.Waifu2x, UpscaleMethod.RealEsrgan, UpscaleMethod.RealSr];

    private OptionButton _upscaleChoice = null!;
    private readonly List<UpscaleBlock> _upscaleBlocks = [];
    private TextureUpscaler? _upscaler;

    /// <summary>The controls of one method: status, progress, its button and cancel.</summary>
    private sealed class UpscaleBlock
    {
        public required UpscaleTool Tool { get; init; }
        public required Label Status { get; init; }
        public required ProgressBar Progress { get; init; }
        public required Button Action { get; init; }
        public required Button Cancel { get; init; }
        public string? Message { get; set; }
    }

    private void BuildUpscale(VBoxContainer column)
    {
        var names = new[] { UiText.L("Aus"), UiText.L("waifu2x (empfohlen)"), "Real-ESRGAN", "RealSR" };
        _upscaleChoice = MenuWidgets.Options(names, Math.Max(0, Array.IndexOf(UpscaleChoices, GameSettings.UpscaleMethod)), i =>
        {
            GameSettings.UpscaleMethod = UpscaleChoices[i];
            TextureUpscale.ApplyChoice(this);
            UpdateUpscaleStatus();
        });
        column.AddChild(MenuWidgets.Row(UiText.L("Texturen hochskalieren"), _upscaleChoice,
            UiText.L("Einheiten, Gebäude, Pflanzen und das Gelände mit doppelt so feinen Texturen, einmalig auf diesem PC aus den " +
            "Originaltexturen errechnet. waifu2x (empfohlen): bleibt dem Aussehen des Originals treu, nur schärfer. Real-ESRGAN: " +
            "weicher, wie neu gemalt („Remaster“), mit mehr Details im Gelände. RealSR: am schärfsten und mit den meisten Details, " +
            "kann aber körnig wirken; die Umwandlung dauert am längsten. Effekte, Wasser und die Oberfläche bleiben original. " +
            "Aus: die Originaltexturen. Wählbar, sobald umgewandelt; wirkt sofort, auch im laufenden Spiel.")));

        // The menus' shared converter: a download or conversion started elsewhere shows its progress here too.
        _upscaler = TextureUpscaler.Shared(this);
        _upscaleBlocks.Clear();
        foreach (var tool in UpscaleTool.All)
            _upscaleBlocks.Add(BuildUpscaleBlock(column, tool));

        _upscaler.ProgressChanged += OnUpscaleProgress;
        _upscaler.Completed += OnUpscaleCompleted;
        TreeExiting += () =>
        {
            if (_upscaler != null && IsInstanceValid(_upscaler))
            {
                _upscaler.ProgressChanged -= OnUpscaleProgress;
                _upscaler.Completed -= OnUpscaleCompleted;
            }
        };
        UpdateUpscaleStatus();

        var demo = UpscaleDemo();
        if (demo != null)
        {
            var method = UpscaleTools.Parse(demo) is { } m && m != UpscaleMethod.Off ? m : UpscaleMethod.RealEsrgan;
            Callable.From(() => UpscaleAction(method)).CallDeferred();
        }
    }

    /// <summary>The value of the debug switch <c>--menu-upscale=METHOD</c>, or null without it.</summary>
    private static string? UpscaleDemo() =>
        OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--menu-upscale=", StringComparison.Ordinal))?["--menu-upscale=".Length..];

    private UpscaleBlock BuildUpscaleBlock(VBoxContainer column, UpscaleTool tool)
    {
        column.AddChild(MenuWidgets.Spacer(4));
        column.AddChild(MenuWidgets.Text(tool.Name, 15, MenuStyle.Text)); // a program's name, the same in every language
        var status = MenuWidgets.Text("", 14, MenuStyle.TextDim);
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.CustomMinimumSize = new Vector2(MenuStyle.Px(300), 0);
        column.AddChild(status);
        var progress = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = true, CustomMinimumSize = new Vector2(0, MenuStyle.Px(18)) };
        column.AddChild(progress);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        var method = tool.Spec.Method;
        var action = MenuWidgets.Button("", () => UpscaleAction(method), minWidth: 260);
        var cancel = MenuWidgets.Button(MenuText.T("translateDialogButtonCancel", "Abbrechen"), () => _upscaler?.Cancel(), minWidth: 140);
        buttons.AddChild(action);
        buttons.AddChild(cancel);
        column.AddChild(buttons);
        return new UpscaleBlock { Tool = tool, Status = status, Progress = progress, Action = action, Cancel = cancel };
    }

    /// <summary>A method's button does what its state needs: download the tool, or convert.</summary>
    private void UpscaleAction(UpscaleMethod method)
    {
        if (_upscaler == null || _upscaler.IsRunning || _upscaleBlocks.FirstOrDefault(b => b.Tool.Spec.Method == method) is not { } block)
            return;
        var started = block.Tool.Locate() == null ? _upscaler.StartDownload(method) : _upscaler.StartConversion(method);
        block.Message = started ? null : _upscaler.LastError;
        UpdateUpscaleStatus();
    }

    private void OnUpscaleProgress(UpscaleProgress progress)
    {
        if (!IsInstanceValid(this))
            return;
        UpdateUpscaleStatus();
    }

    private void OnUpscaleCompleted(UpscaleResult result)
    {
        if (!IsInstanceValid(this) || _upscaleBlocks.FirstOrDefault(b => b.Tool.Spec.Method == result.Method) is not { } block)
            return;
        block.Message = result.Cancelled ? UiText.L("Abgebrochen; Fertiges bleibt erhalten.")
            : result.Errors.Count > 0 ? string.Join(" ", result.Errors.Take(2))
            : result.Phase == UpscalePhase.Download ? UiText.F("{0} ist bereit.", block.Tool.Name)
            : null;
        UpdateUpscaleStatus();
    }

    private void UpdateUpscaleStatus()
    {
        // A method is offered once something of it is converted (the one chosen stays selectable).
        for (var i = 1; i < UpscaleChoices.Length; i++)
            _upscaleChoice.SetItemDisabled(i, !TextureUpscale.HasConversion(UpscaleChoices[i]) && GameSettings.UpscaleMethod != UpscaleChoices[i]);
        foreach (var block in _upscaleBlocks)
            UpdateUpscaleBlock(block);
    }

    private void UpdateUpscaleBlock(UpscaleBlock block)
    {
        var method = block.Tool.Spec.Method;
        var anyRunning = _upscaler?.IsRunning == true;
        var running = anyRunning && _upscaler!.RunningMethod == method;
        var manifest = TextureUpscale.ManifestOf(method);
        var tool = block.Tool.Locate();
        block.Cancel.Visible = running;
        block.Progress.Visible = running;
        block.Action.TooltipText = "";

        string status;
        if (running && _upscaler!.LastProgress is { } progress)
        {
            block.Progress.Value = progress.Fraction;
            status = progress.Phase switch
            {
                UpscalePhase.Download => UiText.F("{0} wird heruntergeladen …", block.Tool.Name),
                UpscalePhase.Plan => UiText.L("Texturen werden ausgewählt …"),
                _ => UiText.P("Umwandlung läuft … {0} von {1} Bild", "Umwandlung läuft … {0} von {1} Bildern", progress.Total, N(progress.Finished), N(progress.Total)),
            };
        }
        else if (running)
        {
            block.Progress.Value = 0;
            status = _upscaler!.RunningPhase == UpscalePhase.Download ? UiText.F("{0} wird heruntergeladen …", block.Tool.Name) : UiText.L("Wird gestartet …");
        }
        else if (GameAssets.Files == null)
        {
            status = UiText.L("Keine Originaldaten gefunden.");
        }
        else if (manifest is { Complete: true })
        {
            status = UiText.P("Umgewandelt: {0} Bild ({1:0} MB).", "Umgewandelt: {0} Bilder ({1:0} MB).", manifest.Converted, N(manifest.Converted), manifest.Bytes / 1048576.0);
        }
        else if (manifest is { Converted: > 0 })
        {
            status = UiText.P("Teilweise umgewandelt: {0} von {1} Bild. Fehlende Texturen bleiben original.",
                "Teilweise umgewandelt: {0} von {1} Bildern. Fehlende Texturen bleiben original.", manifest.Frames, N(manifest.Converted), N(manifest.Frames));
        }
        else if (tool == null)
        {
            status = UiText.F("Dafür wird das freie Programm {0} benötigt (nicht Teil des Spiels).", block.Tool.Name);
        }
        else
        {
            status = UiText.L("Noch nicht umgewandelt. Die Umwandlung dauert einmalig einige Minuten auf der Grafikkarte; das Spiel bleibt spielbar.");
        }

        if (block.Message != null && !running)
            status += "\n" + block.Message;
        block.Status.Text = status;

        if (tool == null)
        {
            block.Action.Text = UiText.F("{0} herunterladen ({1} MB)", block.Tool.Name, block.Tool.Spec.DownloadBytes / 1_048_576);
            block.Action.TooltipText = block.Tool.Credits + "\n" + block.Tool.Spec.DownloadUrl;
            block.Action.Disabled = anyRunning || !block.Tool.CanDownload;
        }
        else
        {
            var complete = manifest is { Complete: true };
            block.Action.Text = complete ? UiText.L("Alles umgewandelt") : manifest is { Converted: > 0 } ? UiText.L("Umwandlung fortsetzen") : UiText.L("Texturen umwandeln");
            block.Action.TooltipText = UiText.F("{0}: {1}\n{2}\nZum erneuten Umwandeln den Ordner „{3}“ in den Spieldaten löschen.", block.Tool.Name, tool,
                block.Tool.Credits, TextureUpscale.ShortDirectoryOf(method));
            block.Action.Disabled = anyRunning || complete || GameAssets.Files == null;
        }
    }

    private static string N(int value) => UiText.Number(value);
}
