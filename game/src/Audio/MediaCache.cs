using Earth2150.Core;
using Earth2150.Formats.Audio;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Where the Godot-playable copies of the original music (Ogg Vorbis) and videos (Ogg Theora) live:
/// <c>user://media_cache/{music,video}/</c>, or the directory given with <c>--media-cache=DIR</c> (or set in code).
/// Paths are absolute OS paths, usable by both ffmpeg and Godot. Also caches the source catalogs of the install.
/// </summary>
public static class MediaCache
{
    public const string DefaultLocation = "user://media_cache";

    private static string? _directory;
    private static IReadOnlyList<MusicTrack>? _music;
    private static IReadOnlyList<VideoClip>? _videos;

    /// <summary>Absolute cache directory. Setting accepts OS paths or user:// paths.</summary>
    public static string Directory
    {
        get => _directory ??= Resolve();
        set => _directory = Normalize(value);
    }

    public static string MusicDirectory => Path.Combine(Directory, "music");
    public static string VideoDirectory => Path.Combine(Directory, "video");

    /// <summary>True when the cache lives inside Godot's user data folder (the default).</summary>
    public static bool IsInUserData =>
        Directory.StartsWith(Path.GetFullPath(OS.GetUserDataDir()), StringComparison.OrdinalIgnoreCase);

    /// <summary>False under <c>--no-save</c> when the cache is in user://. An explicit scratch directory stays writable.</summary>
    public static bool IsWritable => !(RunFlags.NoSave && IsInUserData);

    /// <summary>Music tracks of the mounted install (empty until <see cref="GameAssets.Mount"/> succeeded).</summary>
    public static IReadOnlyList<MusicTrack> MusicTracks =>
        GameAssets.GameDirectory is { } dir ? _music ??= MediaCatalog.ScanMusic(dir) : [];

    /// <summary>Video clips of the mounted install (<c>Video\*.wd1</c>).</summary>
    public static IReadOnlyList<VideoClip> Videos =>
        GameAssets.GameDirectory is { } dir ? _videos ??= MediaCatalog.ScanVideos(dir) : [];

    public static string MusicPath(MusicTrack track) => MusicPath(Path.GetFileNameWithoutExtension(track.FilePath));
    public static string MusicPath(string trackName) => Path.Combine(MusicDirectory, trackName + ".ogg");
    public static string VideoPath(string clipName) => Path.Combine(VideoDirectory, clipName + ".ogv");

    public static bool HasMusic(MusicTrack track) => IsComplete(MusicPath(track));
    public static bool HasVideo(string clipName) => IsComplete(VideoPath(clipName));

    /// <summary>
    /// Number of converted files that match their current source vs. sources, e.g. for an options screen. A file
    /// converted from another source (the install switched to another language: other dubbed videos under the same
    /// names) doesn't count, so the conversion is offered again; it still plays until then.
    /// </summary>
    public static (int Converted, int Total) CountConverted() =>
        (MusicTracks.Count(t => IsCurrent(t.FilePath, MusicPath(t))) + Videos.Count(v => IsCurrent(v.FilePath, VideoPath(v.Name))),
            MusicTracks.Count + Videos.Count);

    private static bool IsComplete(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length > 0;
    }

    // ------------------------------------------------------------------ source stamps

    /// <summary>
    /// Whether a converted file exists and was made from this source: its sidecar (<c>target.src</c>) holds the
    /// source's <see cref="SourceStamp"/>. Caches from before the stamps have no sidecar and count as current (the
    /// stamp is written then), so they aren't converted again for nothing.
    /// </summary>
    public static bool IsCurrent(string source, string target)
    {
        if (!IsComplete(target))
            return false;
        var stamp = SourceStamp(source);
        var sidecar = target + ".src";
        try
        {
            if (File.Exists(sidecar))
                return stamp == null || File.ReadAllText(sidecar).Trim() == stamp;
            if (stamp != null && IsWritable)
                File.WriteAllText(sidecar, stamp);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return true;
    }

    /// <summary>Records which source a converted file was made from (see <see cref="IsCurrent"/>).</summary>
    public static void WriteStamp(string source, string target)
    {
        if (SourceStamp(source) is not { } stamp || !IsWritable)
            return;
        try
        {
            File.WriteAllText(target + ".src", stamp);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static readonly Dictionary<string, (long Length, DateTime Written, string Stamp)> Stamps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A cheap fingerprint of a source file: its size and an FNV-1a hash of its first and last 64 KB. It changes when
    /// the content does (another language's dub), not when a file check or reinstall rewrites the same file with a new
    /// date. Null if the source can't be read.
    /// </summary>
    public static string? SourceStamp(string source)
    {
        try
        {
            var info = new FileInfo(source);
            if (!info.Exists)
                return null;
            lock (Stamps)
            {
                if (Stamps.TryGetValue(source, out var known) && known.Length == info.Length && known.Written == info.LastWriteTimeUtc)
                    return known.Stamp;
            }

            const int Chunk = 64 * 1024;
            var hash = 14695981039346656037UL;
            using (var stream = File.OpenRead(source))
            {
                var buffer = new byte[Chunk];
                void Mix(long offset)
                {
                    stream.Position = offset;
                    var read = stream.Read(buffer, 0, buffer.Length);
                    for (var i = 0; i < read; i++)
                        hash = (hash ^ buffer[i]) * 1099511628211UL;
                }

                Mix(0);
                if (info.Length > Chunk)
                    Mix(Math.Max(Chunk, info.Length - Chunk));
            }

            var stamp = $"{info.Length}:{hash:x16}";
            lock (Stamps)
                Stamps[source] = (info.Length, info.LastWriteTimeUtc, stamp);
            return stamp;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Resolve()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith("--media-cache=", StringComparison.Ordinal))
                return Normalize(arg["--media-cache=".Length..].Trim('"'));
        }

        return Normalize(DefaultLocation);
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path.StartsWith("user://", StringComparison.Ordinal) || path.StartsWith("res://", StringComparison.Ordinal)
            ? ProjectSettings.GlobalizePath(path)
            : path);
}
