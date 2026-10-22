using System.Text.RegularExpressions;

namespace Earth2150.Formats.Audio;

/// <summary>Container of a loose media file, detected from its first bytes (extensions are misleading: videos are <c>.wd1</c>).</summary>
public enum MediaContainer
{
    Unknown,

    /// <summary>MPEG-1 program stream (<c>00 00 01 BA</c>): MPEG-1 video + MP2 audio. Godot cannot play it.</summary>
    MpegProgramStream,

    /// <summary>RIFF AVI: Cinepak or Microsoft Video 1 + PCM. Godot cannot play it.</summary>
    Avi,

    /// <summary>MPEG audio (frame sync <c>FF Ex/Fx</c> or an ID3 tag). The shipped music is MPEG-1 Layer II, which Godot's MP3 decoder rejects.</summary>
    MpegAudio,

    OggTheora,
    OggVorbis,
}

/// <summary>Music situation encoded in the file name.</summary>
public enum MusicMood
{
    /// <summary><c>Main.mp2</c> (no faction) and <c>MAIN{ED,LC,UCS}.MP2</c>.</summary>
    Menu,

    /// <summary><c>*AMB.MP2</c>.</summary>
    Ambient,

    /// <summary><c>*DAY_n</c>.</summary>
    Day,

    /// <summary><c>*night_n</c>.</summary>
    Night,

    /// <summary><c>*WAR_n</c>, combat music.</summary>
    War,

    /// <summary><c>*stat.mp2</c>, presumably the statistics / debriefing screen.</summary>
    Statistics,
}

/// <summary>A track in <c>Music\</c>. <see cref="Faction"/> is ED, LC, UCS or <c>null</c> for <c>Main.mp2</c>.</summary>
public sealed record MusicTrack(string FilePath, string? Faction, MusicMood Mood, int Variant, MediaContainer Container);

/// <summary>A clip in <c>Video\</c>. <see cref="Name"/> is the file name without <c>.wd1</c> (e.g. <c>CS101</c>, <c>intro3</c>).</summary>
public sealed record VideoClip(string FilePath, string Name, MediaContainer Container);

/// <summary>
/// Inventory of the loose media folders next to WDFiles. Nothing here is playable by Godot 4.7 as shipped
/// (verified: <c>AudioStreamMP3</c> fails on the MP2 music; only Ogg Theora video is supported), so the game
/// must transcode (see docs/formats/AUDIO_TEXT.md) or decode in managed code.
/// </summary>
public static partial class MediaCatalog
{
    public const string MusicDirectory = "Music";
    public const string VideoDirectory = "Video";

    public static MediaContainer Detect(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 4 && header[..4].SequenceEqual((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xBA]))
            return MediaContainer.MpegProgramStream;
        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("AVI "u8))
            return MediaContainer.Avi;
        if (header.Length >= 28 && header[..4].SequenceEqual("OggS"u8) && 27 + header[26] + 7 <= header.Length)
        {
            // First page body starts at 27 + segment count; both codecs put a packet-type byte before their name.
            var body = header[(27 + header[26])..];
            if (body[0] == 0x80 && body[1..7].SequenceEqual("theora"u8))
                return MediaContainer.OggTheora;
            if (body[0] == 0x01 && body[1..7].SequenceEqual("vorbis"u8))
                return MediaContainer.OggVorbis;
        }

        if ((header.Length >= 2 && header[0] == 0xFF && (header[1] & 0xE0) == 0xE0) || header.StartsWith("ID3"u8))
            return MediaContainer.MpegAudio;
        return MediaContainer.Unknown;
    }

    public static MediaContainer DetectFile(string path)
    {
        Span<byte> header = stackalloc byte[64];
        using var stream = File.OpenRead(path);
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return Detect(header[..read]);
    }

    public static IReadOnlyList<MusicTrack> ScanMusic(string gameDirectory)
    {
        var dir = Path.Combine(gameDirectory, MusicDirectory);
        if (!Directory.Exists(dir))
            return [];

        var tracks = new List<MusicTrack>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.mp2").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (TryClassifyMusic(Path.GetFileNameWithoutExtension(file), out var faction, out var mood, out var variant))
                tracks.Add(new MusicTrack(file, faction, mood, variant, DetectFile(file)));
        }

        return tracks;
    }

    public static IReadOnlyList<VideoClip> ScanVideos(string gameDirectory)
    {
        var dir = Path.Combine(gameDirectory, VideoDirectory);
        if (!Directory.Exists(dir))
            return [];

        return Directory.EnumerateFiles(dir, "*.wd1").Order(StringComparer.OrdinalIgnoreCase)
            .Select(f => new VideoClip(f, Path.GetFileNameWithoutExtension(f), DetectFile(f)))
            .ToList();
    }

    /// <summary>Parses names like <c>EDDAY_1</c>, <c>Lcnight_2</c>, <c>Ucsstat</c>, <c>MAINLC</c>, <c>Main</c>.</summary>
    public static bool TryClassifyMusic(string name, out string? faction, out MusicMood mood, out int variant)
    {
        faction = null;
        mood = MusicMood.Menu;
        variant = 1;
        var main = MainRegex().Match(name);
        if (main.Success)
        {
            faction = main.Groups[1].Success && main.Groups[1].Length > 0 ? main.Groups[1].Value.ToUpperInvariant() : null;
            return true;
        }

        var m = MusicRegex().Match(name);
        if (!m.Success)
            return false;

        faction = m.Groups[1].Value.ToUpperInvariant();
        mood = m.Groups[2].Value.ToUpperInvariant() switch
        {
            "AMB" => MusicMood.Ambient,
            "DAY" => MusicMood.Day,
            "NIGHT" => MusicMood.Night,
            "WAR" => MusicMood.War,
            _ => MusicMood.Statistics,
        };
        variant = m.Groups[3].Success ? int.Parse(m.Groups[3].ValueSpan) : 1;
        return true;
    }

    [GeneratedRegex(@"^main(ED|LC|UCS)?$", RegexOptions.IgnoreCase)]
    private static partial Regex MainRegex();

    [GeneratedRegex(@"^(ED|LC|UCS)(AMB|DAY|NIGHT|WAR|STAT)(?:_(\d+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex MusicRegex();
}
