using Earth2150.Audio;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// Plays original videos one after another on a top canvas layer (campaign intro, chapter and mission videos, outros)
/// and then runs a continuation. Clips that were not converted yet (see <see cref="MediaConverter"/>) are skipped,
/// so without converted media the continuation runs at once. Optionally pauses the game while playing; the music is
/// silenced and resumes with its previous faction and mood. Each clip can be skipped (Esc / click, see
/// <see cref="CutscenePlayer"/>).
/// </summary>
public partial class CutsceneSequence : CanvasLayer
{
    private readonly Queue<string> _clips = new();
    private Action? _then;
    private bool _pauseGame;
    private bool _skipAll;
    private bool _wasPaused;
    private (string? Faction, Formats.Audio.MusicMood? Mood)? _music;

    /// <summary>Clips of <paramref name="clips"/> that can be played (converted).</summary>
    public static IReadOnlyList<string> Playable(IEnumerable<string> clips) => clips.Where(c => c.Length > 0 && MediaCache.HasVideo(c)).ToList();

    /// <summary>
    /// Plays the converted clips of <paramref name="clips"/> over everything, then calls <paramref name="then"/>.
    /// Returns false (and calls <paramref name="then"/> right away) when none of them can be played. With
    /// <paramref name="skipAll"/>, skipping one clip ends the whole sequence (an intro made of several clips).
    /// </summary>
    public static bool Play(Node anyNode, IEnumerable<string> clips, Action then, bool pauseGame = false, bool skipAll = false)
    {
        var list = clips.ToList();
        var playable = Playable(list);
        foreach (var skipped in list.Except(playable))
            GD.Print($"Cutscene {skipped}: not converted; skipped.");
        if (playable.Count == 0)
        {
            then();
            return false;
        }

        var sequence = new CutsceneSequence
        {
            Name = "CutsceneSequence", Layer = 90, ProcessMode = ProcessModeEnum.Always, _then = then, _pauseGame = pauseGame, _skipAll = skipAll,
        };
        foreach (var clip in playable)
            sequence._clips.Enqueue(clip);
        anyNode.GetTree().Root.AddChild(sequence);
        return true;
    }

    public override void _Ready()
    {
        var tree = GetTree();
        _wasPaused = tree.Paused;
        if (_pauseGame)
            tree.Paused = true;
        if (MusicPlayer.Instance is { } music)
        {
            _music = (music.Faction, music.Mood);
            music.Stop();
        }

        Next();
    }

    private void Next()
    {
        if (!_clips.TryDequeue(out var clip))
        {
            Finish();
            return;
        }

        var player = new CutscenePlayer { Name = "Cutscene" };
        player.Finished += skipped =>
        {
            if (skipped && _skipAll)
                _clips.Clear();
            Callable.From(Next).CallDeferred();
        };
        AddChild(player);
        player.Play(clip);
    }

    private void Finish()
    {
        if (_pauseGame)
            GetTree().Paused = _wasPaused;
        if (_music is { Mood: { } mood } music)
            MusicPlayer.Instance?.Play(music.Faction, mood);
        var then = _then;
        _then = null;
        QueueFree();
        then?.Invoke();
    }
}
