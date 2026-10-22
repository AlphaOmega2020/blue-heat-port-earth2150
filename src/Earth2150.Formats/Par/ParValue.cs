namespace Earth2150.Formats.Par;

/// <summary>
/// One raw PAR field: a little-endian int32 or a length-prefixed string. Every PAR entity stores a bool per field
/// telling which fields are strings, so raw values can be read without knowing the schema.
/// Some <see cref="ParGroupType.Parameter"/> entries store float bit patterns; use <see cref="AsFloat"/>.
/// </summary>
public readonly struct ParValue : IEquatable<ParValue>
{
    private readonly string? _string;

    private ParValue(int value, string? text)
    {
        Int = value;
        _string = text;
    }

    public static ParValue FromInt(int value) => new(value, null);
    public static ParValue FromString(string value) => new(0, value ?? throw new ArgumentNullException(nameof(value)));

    public bool IsString => _string is not null;

    /// <summary>Integer value (0 for string fields).</summary>
    public int Int { get; }

    public uint AsUInt => unchecked((uint)Int);
    public float AsFloat => BitConverter.Int32BitsToSingle(Int);

    /// <summary>String value; throws for integer fields.</summary>
    public string String => _string ?? throw new InvalidOperationException("PAR field is an integer, not a string.");

    public string? StringOrNull => _string;

    public bool Equals(ParValue other) => Int == other.Int && string.Equals(_string, other._string, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is ParValue v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Int, _string);
    public static bool operator ==(ParValue a, ParValue b) => a.Equals(b);
    public static bool operator !=(ParValue a, ParValue b) => !a.Equals(b);

    public override string ToString() => _string is null ? Int.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"\"{_string}\"";
}
