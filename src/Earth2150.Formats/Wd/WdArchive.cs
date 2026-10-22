using System.IO.Compression;
using System.Text;

namespace Earth2150.Formats.Wd;

[Flags]
public enum WdFileFlags : byte
{
    None = 0,
    Compressed = 1,
    Archive = 2,
    Text = 4,
    Named = 8,
    Resource = 16,
    Guid = 32,
}

/// <summary>One file stored in a WD archive. <see cref="Length"/> is the decompressed payload size.</summary>
public sealed record WdEntry(
    string Name,
    WdFileFlags Flags,
    int Offset,
    int StoredLength,
    int Length,
    string? TranslationId,
    int? ResourceType,
    Guid? Guid,
    WdArchive Archive)
{
    public byte[] Read() => Archive.Read(this);
}

/// <summary>
/// Reader for WD archives (zlib-compressed container used by every Earth 2150 data file).
/// Layout: [zlib archive header] [entry payloads...] [zlib central directory] [int32 directory length + 4].
/// Strings are .NET BinaryReader strings (7-bit length prefix).
/// </summary>
public sealed class WdArchive : IDisposable
{
    private static readonly byte[] InfoSignature = [0xFF, 0xA1, 0xD0];

    private readonly FileStream _stream;
    private readonly object _lock = new();

    public string Path { get; }
    public IReadOnlyList<WdEntry> Entries { get; }

    private WdArchive(string path)
    {
        Path = path;
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Entries = ReadDirectory();
    }

    public static WdArchive Open(string path) => new(path);

    /// <summary>Returns the decompressed payload of an entry.</summary>
    public byte[] Read(WdEntry entry)
    {
        var stored = new byte[entry.StoredLength];
        lock (_lock)
        {
            _stream.Position = entry.Offset;
            _stream.ReadExactly(stored);
        }

        if (!entry.Flags.HasFlag(WdFileFlags.Compressed))
            return stored;

        var output = new byte[entry.Length];
        using var zlib = new ZLibStream(new MemoryStream(stored), CompressionMode.Decompress);
        zlib.ReadExactly(output);
        return output;
    }

    /// <summary>
    /// Returns the payload prefixed with the per-file info header (FF A1 D0, flags, optional id/type/guid),
    /// which is how the files exist on disk outside an archive. Some decoders (MSH) expect this framing.
    /// </summary>
    public byte[] ReadFramed(WdEntry entry)
    {
        var payload = Read(entry);
        var flags = entry.Flags & ~(WdFileFlags.Compressed | WdFileFlags.Archive);
        if (flags is WdFileFlags.None or WdFileFlags.Text)
            return payload;

        using var ms = new MemoryStream(payload.Length + 64);
        using (var w = new BinaryWriter(ms, Encoding.Latin1, leaveOpen: true))
        {
            w.Write(InfoSignature);
            w.Write((byte)flags);
            if (flags.HasFlag(WdFileFlags.Named))
                w.Write(entry.TranslationId ?? string.Empty);
            if (flags.HasFlag(WdFileFlags.Resource))
                w.Write(entry.ResourceType ?? 0);
            if (flags.HasFlag(WdFileFlags.Guid))
                w.Write((entry.Guid ?? System.Guid.Empty).ToByteArray());
            w.Write(payload);
        }

        return ms.ToArray();
    }

    private List<WdEntry> ReadDirectory()
    {
        var length = _stream.Length;
        var tail = new byte[4];
        _stream.Position = length - 4;
        _stream.ReadExactly(tail);
        var directoryLength = BitConverter.ToInt32(tail);
        if (directoryLength <= 4 || directoryLength > length)
            throw new InvalidDataException($"{Path}: invalid WD directory length {directoryLength}.");

        var compressed = new byte[directoryLength - 4];
        _stream.Position = length - directoryLength;
        _stream.ReadExactly(compressed);

        using var zlib = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var directory = new MemoryStream();
        zlib.CopyTo(directory);
        directory.Position = 0;

        using var r = new BinaryReader(directory, Encoding.Latin1);
        r.ReadInt64(); // last modification (FILETIME)
        var count = r.ReadInt16();
        var entries = new List<WdEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var name = r.ReadString();
            var flags = (WdFileFlags)r.ReadByte();
            var offset = r.ReadInt32();
            var storedLength = r.ReadInt32();
            var decompressedLength = r.ReadInt32();
            var translationId = flags.HasFlag(WdFileFlags.Named) ? r.ReadString() : null;
            int? resourceType = flags.HasFlag(WdFileFlags.Resource) ? r.ReadInt32() : null;
            Guid? guid = flags.HasFlag(WdFileFlags.Guid) ? new Guid(r.ReadBytes(16)) : null;
            entries.Add(new WdEntry(name, flags, offset, storedLength, decompressedLength, translationId, resourceType, guid, this));
        }

        return entries;
    }

    public void Dispose() => _stream.Dispose();
}
