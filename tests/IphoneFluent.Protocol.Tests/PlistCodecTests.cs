using IphoneFluent.AppleProtocol.Plist;

namespace IphoneFluent.Protocol.Tests;

public sealed class PlistCodecTests
{
    private static PlistValue BuildSamplePlist()
    {
        return PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["Name"] = PlistValue.String("iPhone 16 Pro"),
            ["Unicode"] = PlistValue.String("Halo \u65E5\u672C\u8A9E"),
            ["Port"] = PlistValue.Integer(62078),
            ["Negative"] = PlistValue.Integer(-42),
            ["Flags"] = PlistValue.UInteger(ulong.MaxValue - 5),
            ["Ratio"] = PlistValue.Real(123.456),
            ["Enabled"] = PlistValue.Boolean(true),
            ["Disabled"] = PlistValue.Boolean(false),
            ["Payload"] = PlistValue.Data([0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02]),
            ["Timestamp"] = PlistValue.Date(new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.Zero)),
            ["Items"] = PlistValue.Array([
                PlistValue.String("first"),
                PlistValue.Integer(2),
                PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
                {
                    ["NestedKey"] = PlistValue.Boolean(true)
                })
            ])
        });
    }

    [Fact]
    public void XmlRoundTrip_PreservesAllTypes()
    {
        var original = BuildSamplePlist();
        byte[] xml = PlistCodec.ToXmlBytes(original);
        var parsed = PlistCodec.Parse(xml);
        Assert.Equal(original, parsed);
    }

    [Fact]
    public void BinaryRoundTrip_PreservesAllTypes()
    {
        var original = BuildSamplePlist();
        byte[] bin = PlistCodec.ToBinaryBytes(original);
        Assert.Equal("bplist00"u8.ToArray(), bin[..8]);
        var parsed = PlistCodec.Parse(bin);
        Assert.Equal(original, parsed);
    }
}
