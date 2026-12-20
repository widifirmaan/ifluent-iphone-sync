namespace IphoneFluent.AppleProtocol.Plist;

public enum PlistKind
{
    Dictionary,
    Array,
    String,
    Integer,
    UInteger,
    Real,
    Boolean,
    Data,
    Date
}

public sealed class PlistValue : IEquatable<PlistValue>
{
    public PlistKind Kind { get; }
    public Dictionary<string, PlistValue>? DictValue { get; }
    public List<PlistValue>? ArrayValue { get; }
    public string? StringValue { get; }
    public long IntValue { get; }
    public ulong UIntValue { get; }
    public double RealValue { get; }
    public bool BoolValue { get; }
    public byte[]? DataValue { get; }
    public DateTimeOffset DateValue { get; }

    private PlistValue(
        PlistKind kind,
        Dictionary<string, PlistValue>? dict = null,
        List<PlistValue>? array = null,
        string? str = null,
        long intVal = 0,
        ulong uintVal = 0,
        double realVal = 0,
        bool boolVal = false,
        byte[]? data = null,
        DateTimeOffset dateVal = default)
    {
        Kind = kind;
        DictValue = dict;
        ArrayValue = array;
        StringValue = str;
        IntValue = intVal;
        UIntValue = uintVal;
        RealValue = realVal;
        BoolValue = boolVal;
        DataValue = data;
        DateValue = dateVal;
    }

    public static PlistValue Dict(Dictionary<string, PlistValue>? dict = null) =>
        new(PlistKind.Dictionary, dict: dict ?? new Dictionary<string, PlistValue>(StringComparer.Ordinal));

    public static PlistValue Array(List<PlistValue>? items = null) =>
        new(PlistKind.Array, array: items ?? new List<PlistValue>());

    public static PlistValue String(string value) => new(PlistKind.String, str: value);
    public static PlistValue Integer(long value) => new(PlistKind.Integer, intVal: value, uintVal: value >= 0 ? (ulong)value : 0);
    public static PlistValue UInteger(ulong value) => new(PlistKind.UInteger, intVal: value <= long.MaxValue ? (long)value : 0, uintVal: value);
    public static PlistValue Real(double value) => new(PlistKind.Real, realVal: value);
    public static PlistValue Boolean(bool value) => new(PlistKind.Boolean, boolVal: value);
    public static PlistValue Data(byte[] value) => new(PlistKind.Data, data: value);
    public static PlistValue Date(DateTimeOffset value) => new(PlistKind.Date, dateVal: value);

    public PlistValue? Get(string key) =>
        DictValue is not null && DictValue.TryGetValue(key, out var v) ? v : null;

    public string? AsString() => StringValue;
    public bool? AsBool() => Kind == PlistKind.Boolean ? BoolValue : null;
    public long? AsInt64() => Kind switch
    {
        PlistKind.Integer => IntValue,
        PlistKind.UInteger when UIntValue <= long.MaxValue => (long)UIntValue,
        _ => null
    };
    public ulong? AsUInt64() => Kind switch
    {
        PlistKind.UInteger => UIntValue,
        PlistKind.Integer when IntValue >= 0 => (ulong)IntValue,
        _ => null
    };
    public double? AsDouble() => Kind switch
    {
        PlistKind.Real => RealValue,
        PlistKind.Integer => IntValue,
        PlistKind.UInteger => UIntValue,
        _ => null
    };
    public byte[]? AsData() => DataValue;
    public Dictionary<string, PlistValue>? AsDict() => DictValue;
    public List<PlistValue>? AsArray() => ArrayValue;

    public static implicit operator PlistValue(string value) => String(value);
    public static implicit operator PlistValue(long value) => Integer(value);
    public static implicit operator PlistValue(int value) => Integer(value);
    public static implicit operator PlistValue(ulong value) => UInteger(value);
    public static implicit operator PlistValue(bool value) => Boolean(value);
    public static implicit operator PlistValue(double value) => Real(value);
    public static implicit operator PlistValue(byte[] value) => Data(value);

    public bool Equals(PlistValue? other)
    {
        if (other is null || Kind != other.Kind)
        {
            return false;
        }
        return Kind switch
        {
            PlistKind.String => string.Equals(StringValue, other.StringValue, StringComparison.Ordinal),
            PlistKind.Integer => IntValue == other.IntValue,
            PlistKind.UInteger => UIntValue == other.UIntValue,
            PlistKind.Real => BitConverter.DoubleToInt64Bits(RealValue) == BitConverter.DoubleToInt64Bits(other.RealValue),
            PlistKind.Boolean => BoolValue == other.BoolValue,
            PlistKind.Data => DataValue is not null && other.DataValue is not null && DataValue.AsSpan().SequenceEqual(other.DataValue),
            PlistKind.Date => DateValue.Equals(other.DateValue),
            PlistKind.Array => ArrayValue is not null && other.ArrayValue is not null && ArrayValue.SequenceEqual(other.ArrayValue),
            PlistKind.Dictionary => DictEquals(DictValue!, other.DictValue!),
            _ => false
        };
    }

    public override bool Equals(object? obj) => Equals(obj as PlistValue);

    public override int GetHashCode() => Kind switch
    {
        PlistKind.String => HashCode.Combine(Kind, StringValue),
        PlistKind.Integer => HashCode.Combine(Kind, IntValue),
        PlistKind.UInteger => HashCode.Combine(Kind, UIntValue),
        PlistKind.Real => HashCode.Combine(Kind, BitConverter.DoubleToInt64Bits(RealValue)),
        PlistKind.Boolean => HashCode.Combine(Kind, BoolValue),
        PlistKind.Date => HashCode.Combine(Kind, DateValue),
        PlistKind.Data => HashData(Kind, DataValue),
        _ => (int)Kind
    };

    private static int HashData(PlistKind kind, byte[]? data)
    {
        var hash = new HashCode();
        hash.Add(kind);
        if (data is not null)
        {
            hash.AddBytes(data);
        }
        return hash.ToHashCode();
    }

    private static bool DictEquals(Dictionary<string, PlistValue> a, Dictionary<string, PlistValue> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }
        foreach (var (k, v) in a)
        {
            if (!b.TryGetValue(k, out var bv) || !v.Equals(bv))
            {
                return false;
            }
        }
        return true;
    }
}
