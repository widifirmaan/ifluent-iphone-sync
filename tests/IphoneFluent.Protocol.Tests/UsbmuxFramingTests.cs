using System.Buffers.Binary;
using System.Net;
using IphoneFluent.AppleProtocol.Lockdown;
using IphoneFluent.AppleProtocol.Plist;
using IphoneFluent.AppleProtocol.Usbmux;

namespace IphoneFluent.Protocol.Tests;

public sealed class UsbmuxFramingTests
{
    [Fact]
    public void FramePacket_WritesUsbmuxdHeaderLittleEndian()
    {
        byte[] payload = "<plist/>"u8.ToArray();
        byte[] packet = UsbmuxClient.FramePacket(42, payload);

        Assert.Equal(16 + payload.Length, packet.Length);
        Assert.Equal((uint)(16 + payload.Length), BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(0, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8, 4)));
        Assert.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12, 4)));
        Assert.Equal(payload, packet[16..]);
    }

    [Fact]
    public void ParseDeviceEntry_HandlesUsbAndDarwinIpv4AndIpv6SockAddr()
    {
        var usbEntry = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
        {
            ["DeviceID"] = PlistValue.Integer(7),
            ["Properties"] = PlistValue.Dict(new Dictionary<string, PlistValue>(StringComparer.Ordinal)
            {
                ["ConnectionType"] = PlistValue.String("USB"),
                ["SerialNumber"] = PlistValue.String("UDID-USB-7")
            })
        });

        var parsedUsb = UsbmuxClient.ParseDeviceEntry(usbEntry);
        Assert.NotNull(parsedUsb);
        Assert.Equal(7u, parsedUsb.DeviceId);
        Assert.Equal("UDID-USB-7", parsedUsb.Udid);
        Assert.Equal(UsbmuxConnectionKind.Usb, parsedUsb.ConnectionKind);

        byte[] darwinV4 = new byte[16];
        darwinV4[0] = 0x10;
        darwinV4[1] = 2; // AF_INET
        darwinV4[4] = 192;
        darwinV4[5] = 168;
        darwinV4[6] = 10;
        darwinV4[7] = 55;

        var ip4 = UsbmuxClient.ParseSockAddr(darwinV4);
        Assert.Equal(IPAddress.Parse("192.168.10.55"), ip4);

        byte[] darwinV6 = new byte[28];
        darwinV6[0] = 0x1C;
        darwinV6[1] = 30; // Darwin AF_INET6
        darwinV6[8] = 0xfe;
        darwinV6[9] = 0x80;
        darwinV6[23] = 1;
        var ip6 = UsbmuxClient.ParseSockAddr(darwinV6);
        Assert.Equal(IPAddress.Parse("fe80::1"), ip6);
    }

    [Fact]
    public void PairingRecord_XmlRoundTrip_PreservesFields()
    {
        var record = new PairingRecord
        {
            DeviceCertificate = "-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----\n"u8.ToArray(),
            HostCertificate = "-----BEGIN CERTIFICATE-----\nBBBB\n-----END CERTIFICATE-----\n"u8.ToArray(),
            RootCertificate = "-----BEGIN CERTIFICATE-----\nCCCC\n-----END CERTIFICATE-----\n"u8.ToArray(),
            HostPrivateKey = "-----BEGIN PRIVATE KEY-----\nDDDD\n-----END PRIVATE KEY-----\n"u8.ToArray(),
            RootPrivateKey = "-----BEGIN PRIVATE KEY-----\nEEEE\n-----END PRIVATE KEY-----\n"u8.ToArray(),
            SystemBuid = "SYS-1234",
            HostId = "HOST-5678",
            EscrowBag = [9, 8, 7],
            WifiMacAddress = "aa:bb:cc:dd:ee:ff",
            Udid = "UDID-1"
        };

        byte[] xml = record.ToXmlBytes();
        var reloaded = PairingRecord.Parse(xml);

        Assert.Equal("SYS-1234", reloaded.SystemBuid);
        Assert.Equal("HOST-5678", reloaded.HostId);
        Assert.Equal([9, 8, 7], reloaded.EscrowBag);
        Assert.Equal("aa:bb:cc:dd:ee:ff", reloaded.WifiMacAddress);
    }
}
