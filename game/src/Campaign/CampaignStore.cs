using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Mission.Campaigns;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// Campaign saves, one per faction: <c>user://campaign_ucs.json</c>, <c>campaign_ed.json</c>, <c>campaign_lc.json</c>
/// (format: <see cref="CampaignState"/>), or in the directory given with <c>--campaign-dir=DIR</c> (tests).
/// Under <c>--no-save</c> nothing is written into user:// (progress then lives in memory for this run, see
/// <see cref="CampaignSession"/>); an explicit <c>--campaign-dir</c> stays writable, like <c>--media-cache</c>.
/// Files are written to a temporary name and then moved, so a crash never leaves half a save.
/// </summary>
public static class CampaignStore
{
    public const string DefaultDirectory = "user://";

    private static string? _directory;

    /// <summary>Absolute directory of the saves.</summary>
    public static string Directory => _directory ??= Resolve();

    /// <summary>True when <c>--campaign-dir</c> redirected the saves (tests).</summary>
    public static bool IsRedirected => OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--campaign-dir=", StringComparison.Ordinal));

    /// <summary>False under <c>--no-save</c>, unless the saves were redirected to an explicit directory.</summary>
    public static bool IsWritable => !RunFlags.NoSave || IsRedirected;

    public static string PathOf(ParFaction faction) => Path.Combine(Directory, $"campaign_{faction.ToString().ToLowerInvariant()}.json");

    public static bool Exists(ParFaction faction) => File.Exists(PathOf(faction));

    /// <summary>The saved campaign of a faction, or null if there is none or it cannot be read (a warning is logged).</summary>
    public static CampaignState? Load(ParFaction faction)
    {
        var path = PathOf(faction);
        if (!File.Exists(path))
            return null;
        try
        {
            return CampaignState.FromJson(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException
                                      or FormatException or NotSupportedException)
        {
            GD.PushWarning($"Campaign save {path} could not be read: {e.Message}");
            return null;
        }
    }

    /// <summary>Writes a campaign (no-op returning false when <see cref="IsWritable"/> is false or writing fails).</summary>
    public static bool Save(ParFaction faction, CampaignState state)
    {
        if (!IsWritable)
            return false;
        var path = PathOf(faction);
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, state.ToJson());
            File.Move(temp, path, overwrite: true);
            GD.Print($"Campaign saved: {path}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Campaign save {path} could not be written: {e.Message}");
            return false;
        }
    }

    /// <summary>Removes a faction's save (new campaign). No-op when not writable.</summary>
    public static void Delete(ParFaction faction)
    {
        if (!IsWritable)
            return;
        try
        {
            File.Delete(PathOf(faction));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Campaign save {PathOf(faction)} could not be deleted: {e.Message}");
        }
    }

    private static string Resolve()
    {
        var arg = OS.GetCmdlineUserArgs().Where(a => a.StartsWith("--campaign-dir=", StringComparison.Ordinal))
            .Select(a => a["--campaign-dir=".Length..].Trim('"')).FirstOrDefault();
        var dir = arg is { Length: > 0 } ? arg : DefaultDirectory;
        return dir.StartsWith("user://", StringComparison.Ordinal) || dir.StartsWith("res://", StringComparison.Ordinal)
            ? ProjectSettings.GlobalizePath(dir)
            : Path.GetFullPath(dir);
    }
}
