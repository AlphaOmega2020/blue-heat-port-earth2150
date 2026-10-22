using Earth2150.Formats;
using Earth2150.Formats.Wd;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Scripting.Tests;

/// <summary>
/// Runs every shipped script (all versions in all archives) against a stub host. Skips (passes with a note)
/// when no game installation is found.
/// </summary>
public class CorpusTests(ITestOutputHelper output)
{
    /// <summary>Each script runs once per seed; different stub answers take different branches.</summary>
    private const int Seeds = 4;

    /// <summary>Stub engine: records natives and answers with deterministic plausible values.</summary>
    private sealed class StubHost(int seed) : IScriptHost
    {
        private uint _state = (uint)seed * 2654435761u + 1;

        private int Next(int max)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (int)(_state % (uint)max);
        }

        public int CallNative(in NativeCall call)
        {
            // touch every argument so bad stack layouts surface as faults
            for (var i = 0; i < call.ArgumentCount; i++)
            {
                var p = call.Function.Parameters[i];
                if (p.IsString)
                    call.GetString(i);
                else
                    call.Arg(i);
            }

            _ = call.This;
            var f = call.Function;
            if (f.ReturnsString)
                return call.ReturnString("stub");
            if (f.ReturnsObject)
                return Next(4) == 0 ? 0 : 1000 + Next(50);
            return f.ReturnType == "void" ? 0 : Next(4);
        }
    }

    [Fact]
    public void All_shipped_scripts_run_without_interpreter_faults()
    {
        var dir = GameInstall.Find();
        if (dir is null)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
            return;
        }

        using var fs = GameFileSystem.Mount(dir);
        var entries = EcoLoader.ListAllVersions(fs).ToList();
        var coverage = new ScriptCoverage();
        var options = new ScriptOptions { Coverage = coverage, DivideError = DivideErrorBehavior.ReturnZero };
        var failures = new List<string>();
        var staticForms = new HashSet<string>();
        var staticNatives = new HashSet<int>();
        int scripts = 0, invocations = 0, divideErrors = 0;
        long instructions = 0;

        foreach (var entry in entries)
        {
            var file = EcoLoader.FromEntry(entry);
            scripts++;
            var where = $"{Path.GetFileName(entry.Archive.Path)}:{entry.Name}";
            foreach (var problem in file.Program.Problems)
                failures.Add($"{where}: link problem: {problem}");
            foreach (var ins in file.Program.Instructions)
            {
                staticForms.Add(InstructionForms.Name(ins.Form));
                if (ins.Op == Op.CallNative)
                    staticNatives.Add(ins.NativeId);
            }

            Assert.NotEqual(SlotLayout.Unknown, file.Layout);
            for (var seed = 1; seed <= Seeds; seed++)
            {
                var s = ScriptInstance.Create(file, new StubHost(seed * 7919 + scripts), 4242, options);
                try
                {
                    s.Initialize();
                    invocations++;
                    for (var t = 0; t < 200; t++)
                        s.Tick();
                    for (var st = 0; st < file.States.Count; st++)
                    {
                        s.RunState(st);
                        invocations++;
                    }

                    for (var slot = 0; slot < file.Commands.Count; slot++)
                    {
                        if (s.HasCommand(slot))
                        {
                            s.ExecuteCommand(slot, Enumerable.Repeat(seed, s.CommandArgumentCount(slot)).ToArray());
                            invocations++;
                        }
                    }

                    for (var ev = 0; ev < file.Events.Count; ev++)
                    {
                        if (!s.HasEvent(ev))
                            continue;
                        var n = s.EventArgumentCount(ev);
                        Assert.Equal(ScriptSlots.EventArgumentCount(file.Layout, ev), n);
                        s.RaiseEvent(ev, Enumerable.Repeat(seed, n).ToArray());
                        invocations++;
                    }

                    var members = s.DescribeMembers();
                    Assert.Equal(file.DataSize / 4, members.Count);
                    s.ReleaseReferences();
                    s.LoadState(s.SaveState());
                    s.Uninitialize();
                }
                catch (ScriptFaultException ex)
                {
                    failures.Add($"{where} (seed {seed}): {ex.Message}");
                }

                instructions += s.InstructionsExecuted;
                divideErrors += s.DivideErrors;
            }
        }

        var forms = coverage.Forms;
        var natives = coverage.Natives;
        output.WriteLine($"scripts: {scripts}, invocations: {invocations}, instructions executed: {instructions:N0}, divide errors absorbed (stub data): {divideErrors}");
        output.WriteLine($"instruction forms: {forms.Count} executed of {staticForms.Count} present in the corpus");
        foreach (var missing in staticForms.Except(forms.Keys).Order())
            output.WriteLine($"  not executed: {missing}");
        output.WriteLine($"native ids: {natives.Count} called of {staticNatives.Count} referenced");
        output.WriteLine($"  not called: {string.Join(", ", staticNatives.Except(natives.Keys).Order())}");
        foreach (var f in failures.Take(50))
            output.WriteLine("FAULT " + f);

        Assert.Equal(279, scripts);
        Assert.Empty(failures);
    }

    [Fact]
    public void Script_tables_match_their_class_layouts()
    {
        var dir = GameInstall.Find();
        if (dir is null)
        {
            output.WriteLine("SKIPPED: no Earth 2150 installation found.");
            return;
        }

        using var fs = GameFileSystem.Mount(dir);
        var count = 0;
        foreach (var entry in EcoLoader.List(fs))
        {
            var file = EcoLoader.FromEntry(entry);
            Assert.Equal(file.Layout, ScriptSlots.GuessLayout(file.Commands.Count, file.Events.Count));
            Assert.Equal(ScriptSlots.CommandNames(file.Layout).Count, file.Commands.Count);
            Assert.Equal(ScriptSlots.EventNames(file.Layout).Count, file.Events.Count);
            count++;
        }

        Assert.Equal(143, count); // the patched set: Update001.wd replaces every Scripts.wd entry
        var tank = EcoLoader.Load(fs, @"Scripts\Units\Tank.eco");
        Assert.Equal(ScriptClass.Tank, tank.Class);
        Assert.Equal("translateCommandMove", tank.GetCommandButton(tank.CommandSlot("Move"))!.Labels[0]);
    }
}
