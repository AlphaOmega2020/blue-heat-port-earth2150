using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Earth2150.Simulation.Replay;

/// <summary>
/// Turns <see cref="Command"/> records into JSON objects and back, generically: every command is a positional record,
/// so its primary constructor's parameters (with the properties of the same names) are its fields. Supported field
/// types: integers, booleans, strings, enums, nullables of those, <c>(int X, int Y)</c> tuples and lists of any of
/// them. New commands and new optional parameters need no changes here; a field missing from older files takes the
/// parameter's default value.
/// <para>Format: <c>{"type":"MoveCommand","Player":1,"UnitIds":[4,5],"TargetX":30,"TargetY":12,"TargetLayer":0}</c>.</para>
/// </summary>
public static class CommandCodec
{
    private sealed record Shape(Type Type, ConstructorInfo Constructor, ParameterInfo[] Parameters, PropertyInfo[] Properties);

    private static readonly Dictionary<string, Shape> ByName = new(StringComparer.Ordinal);
    private static readonly Dictionary<Type, Shape> ByType = new();
    private static readonly object Gate = new();

    static CommandCodec() => Register(typeof(Command).Assembly);

    /// <summary>Adds the command records of another assembly (commands defined outside the simulation).</summary>
    public static void Register(Assembly assembly)
    {
        lock (Gate)
        {
            foreach (var type in assembly.GetTypes().Where(t => !t.IsAbstract && typeof(Command).IsAssignableFrom(t)))
                ShapeOf(type);
        }
    }

    private static Shape ShapeOf(Type type)
    {
        lock (Gate)
        {
            if (ByType.TryGetValue(type, out var known))
                return known;
            // The primary constructor: the public one with the most parameters (records also have a copy constructor,
            // which is protected).
            var constructor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).OrderByDescending(c => c.GetParameters().Length).First();
            var parameters = constructor.GetParameters();
            var properties = parameters.Select(p => type.GetProperty(p.Name!, BindingFlags.Public | BindingFlags.Instance)
                                                    ?? throw new NotSupportedException($"{type.Name}.{p.Name} has no property")).ToArray();
            var shape = new Shape(type, constructor, parameters, properties);
            ByType[type] = shape;
            ByName[type.Name] = shape;
            return shape;
        }
    }

    /// <summary>Writes one command as a JSON object.</summary>
    public static void Write(Utf8JsonWriter writer, Command command)
    {
        var shape = ShapeOf(command.GetType());
        writer.WriteStartObject();
        writer.WriteString("type", shape.Type.Name);
        for (var i = 0; i < shape.Parameters.Length; i++)
        {
            writer.WritePropertyName(shape.Parameters[i].Name!);
            WriteValue(writer, shape.Properties[i].GetValue(command), shape.Parameters[i].ParameterType);
        }

        writer.WriteEndObject();
    }

    /// <summary>Reads a command written by <see cref="Write"/>.</summary>
    public static Command Read(JsonElement element)
    {
        var name = element.GetProperty("type").GetString() ?? throw new InvalidDataException("command without type");
        Shape? shape;
        lock (Gate)
            ByName.TryGetValue(name, out shape);
        if (shape == null)
            throw new InvalidDataException($"unknown command type '{Clip(name)}'");
        var args = new object?[shape.Parameters.Length];
        for (var i = 0; i < args.Length; i++)
        {
            var parameter = shape.Parameters[i];
            if (element.TryGetProperty(parameter.Name!, out var value))
                args[i] = ReadValue(value, parameter.ParameterType);
            else if (parameter.HasDefaultValue)
                args[i] = parameter.DefaultValue;
            else
                args[i] = parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null;
        }

        try
        {
            return (Command)shape.Constructor.Invoke(args);
        }
        catch (TargetInvocationException e)
        {
            // Reflection wraps whatever a record's constructor throws; SaveStore.Read and NetProtocol.Decode do not catch that.
            throw new InvalidDataException($"command {Clip(name)} rejected its fields: {Clip(e.InnerException?.Message ?? e.Message)}", e.InnerException ?? e);
        }
    }

    /// <summary>Cuts a text from a damaged file or packet for an error message (the save list logs the message).</summary>
    internal static string Clip(string text) =>
        text.Length <= 64 ? text : text[..(char.IsHighSurrogate(text[63]) ? 63 : 64)] + "...";

    /// <summary>One command as a JSON string (for logs and tests).</summary>
    public static string ToJson(Command command)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            Write(writer, command);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static Command FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Read(document.RootElement);
    }

    // ------------------------------------------------------------------------------------------------ values

    private static void WriteValue(Utf8JsonWriter writer, object? value, Type type)
    {
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        type = Nullable.GetUnderlyingType(type) ?? type;
        switch (value)
        {
            case int i:
                writer.WriteNumberValue(i);
                return;
            case long l:
                writer.WriteNumberValue(l);
                return;
            case short or byte or sbyte or ushort or uint:
                writer.WriteNumberValue(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                return;
            case ulong u:
                writer.WriteStringValue(u.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return;
            case bool b:
                writer.WriteBooleanValue(b);
                return;
            case string s:
                writer.WriteStringValue(s);
                return;
            case Enum e:
                writer.WriteNumberValue(Convert.ToInt64(e, System.Globalization.CultureInfo.InvariantCulture));
                return;
            case ITuple tuple:
            {
                var types = value.GetType().GetGenericArguments();
                writer.WriteStartArray();
                for (var i = 0; i < tuple.Length; i++)
                    WriteValue(writer, tuple[i], types[i]);
                writer.WriteEndArray();
                return;
            }

            case IEnumerable sequence:
            {
                var elementType = ElementType(type) ?? ElementType(value.GetType()) ?? typeof(object);
                writer.WriteStartArray();
                foreach (var item in sequence)
                    WriteValue(writer, item, elementType);
                writer.WriteEndArray();
                return;
            }
        }

        throw new NotSupportedException($"command field of type {value.GetType().Name} cannot be recorded");
    }

    private static object? ReadValue(JsonElement value, Type type)
    {
        // A value type (a number, an enum, a cell) is never written as null. In a damaged file reflection would read such a
        // null as 0, and a List of a value type would refuse it with an ArgumentNullException.
        if (value.ValueKind == JsonValueKind.Null)
            return !type.IsValueType || Nullable.GetUnderlyingType(type) != null
                ? null
                : throw new InvalidDataException($"null is not a {type.Name}");
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying != null)
            return ReadValue(value, underlying);
        if (type == typeof(int))
            return value.GetInt32();
        if (type == typeof(long))
            return value.GetInt64();
        // Out-of-range numbers in a damaged file throw FormatException or InvalidDataException, not OverflowException
        // (see CommandLog.Read).
        if (type == typeof(ulong))
            return ulong.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var u)
                ? u
                : throw new FormatException($"{Clip(value.GetRawText())} is not a {type.Name}");
        if (type == typeof(bool))
            return value.GetBoolean();
        if (type == typeof(string))
            return value.GetString();
        if (type.IsEnum)
        {
            // Enum.ToObject would silently truncate an out-of-range number to the enum's underlying type.
            var number = value.GetInt64();
            return FitsEnum(number, Type.GetTypeCode(type))
                ? Enum.ToObject(type, number)
                : throw new InvalidDataException($"{Clip(value.GetRawText())} does not fit a {type.Name}");
        }

        if (type.IsPrimitive)
            return ConvertNumber(value, type);

        if (type.IsValueType && typeof(ITuple).IsAssignableFrom(type))
        {
            var types = type.GetGenericArguments();
            // A damaged file's array of the wrong length would otherwise fail with an index error or a missing constructor.
            if (value.GetArrayLength() != types.Length)
                throw new InvalidDataException($"{Clip(value.GetRawText())} does not have the {types.Length} values of a {type.Name}");
            var items = value.EnumerateArray().Select((item, i) => ReadValue(item, types[i])).ToArray();
            return Activator.CreateInstance(type, items);
        }

        if (ElementType(type) is { } elementType)
        {
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
            foreach (var item in value.EnumerateArray())
                list.Add(ReadValue(item, elementType));
            if (type.IsArray)
            {
                var array = Array.CreateInstance(elementType, list.Count);
                list.CopyTo(array, 0);
                return array;
            }

            return list;
        }

        throw new NotSupportedException($"command field of type {type.Name} cannot be read");
    }

    /// <summary>Whether an enum's underlying type (<paramref name="code"/>) holds <paramref name="number"/>; checked without boxing.</summary>
    private static bool FitsEnum(long number, TypeCode code) => code switch
    {
        TypeCode.SByte => number is >= sbyte.MinValue and <= sbyte.MaxValue,
        TypeCode.Byte => number is >= byte.MinValue and <= byte.MaxValue,
        TypeCode.Int16 => number is >= short.MinValue and <= short.MaxValue,
        TypeCode.UInt16 => number is >= ushort.MinValue and <= ushort.MaxValue,
        TypeCode.Int32 => number is >= int.MinValue and <= int.MaxValue,
        TypeCode.UInt32 => number is >= uint.MinValue and <= uint.MaxValue,
        // Write stores an enum as a long, so a ulong enum is never written negative.
        TypeCode.UInt64 => number >= 0,
        _ => true,
    };

    private static object ConvertNumber(JsonElement value, Type type)
    {
        try
        {
            return Convert.ChangeType(value.GetInt64(), type, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (OverflowException e)
        {
            throw new InvalidDataException($"{Clip(value.GetRawText())} does not fit a {type.Name}", e);
        }
    }

    /// <summary>Element type of an array or a generic sequence (IReadOnlyList&lt;T&gt;, List&lt;T&gt;, ...), else null.</summary>
    private static Type? ElementType(Type type)
    {
        if (type == typeof(string))
            return null;
        if (type.IsArray)
            return type.GetElementType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return type.GetGenericArguments()[0];
        return type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
    }
}
