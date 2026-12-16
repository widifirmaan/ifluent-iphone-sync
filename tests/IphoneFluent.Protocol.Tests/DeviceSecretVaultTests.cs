using IphoneFluent.AppleProtocol.Security;

namespace IphoneFluent.Protocol.Tests;

public sealed class DeviceSecretVaultTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "IphoneFluentVaultTests_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveAndLoadDevice_ProtectsPinWithDpapiAndRoundTripsIdentity()
    {
        var vault = new DeviceSecretVault(_tempDir);
        const string udid = "00008140-001A2B3C4D5E001E";
        const string pin = "258064";

        var (edPriv, edPub) = AppleCrypto.GenerateEd25519KeyPair();
        byte[] altIrk = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

        vault.SaveDevice(new StoredDeviceRecord
        {
            Udid = udid,
            DeviceName = "iPhone Utama",
            DeviceModel = "iPhone17,2",
            LastWifiIp = "192.168.1.44",
            LastWifiPort = 51000,
            Pin = pin,
            NoPin = false,
            RemotePairingIdentity = new RemotePairingIdentity("host-id-1", edPub, edPriv, altIrk, "acct-1")
        });

        string diskFile = Path.Combine(_tempDir, "devices", $"{udid}.vault.json");
        Assert.True(File.Exists(diskFile));
        string rawJson = File.ReadAllText(diskFile);
        Assert.DoesNotContain(pin, rawJson, StringComparison.Ordinal);

        var loaded = vault.LoadDevice(udid);
        Assert.NotNull(loaded);
        Assert.Equal(pin, loaded.Pin);
        Assert.False(loaded.NoPin);
        Assert.Equal("192.168.1.44", loaded.LastWifiIp);
        Assert.Equal(edPriv, loaded.RemotePairingIdentity?.PrivateKey);
        Assert.Equal(altIrk, loaded.RemotePairingIdentity?.AltIrk);

        vault.SaveDevicePin(udid, null, noPin: true);
        var updated = vault.LoadDevice(udid);
        Assert.True(updated?.NoPin);
        Assert.Null(updated?.Pin);
    }

    [Fact]
    public void UpdateBluetoothMac_And_DeleteDevice_PersistAndDeleteCleanly()
    {
        var vault = new DeviceSecretVault(_tempDir);
        const string udid = "00000000-0000000000000001";
        vault.SaveDevice(new StoredDeviceRecord { Udid = udid, DeviceName = "Test iPhone" });

        vault.UpdateBluetoothMac(udid, "02:00:00:00:00:01");
        var loaded = vault.LoadDevice(udid);
        Assert.Equal("02:00:00:00:00:01", loaded?.BluetoothMac);

        Assert.True(vault.DeleteDevice(udid));
        Assert.Null(vault.LoadDevice(udid));
        Assert.False(vault.DeleteDevice(udid));
    }

    [Fact]
    public void ClearAllDevices_And_ClearInbox_RemoveAllStoredEntries()
    {
        var vault = new DeviceSecretVault(_tempDir);
        vault.SaveDevice(new StoredDeviceRecord { Udid = "UDID-OLD-1", DeviceName = "OldPhone", Pin = "1234" });
        vault.SaveDevice(new StoredDeviceRecord { Udid = "UDID-NEW-2", DeviceName = "NewPhone", NoPin = true });
        Assert.Equal(2, vault.ListDevices().Count);

        int removed = vault.ClearAllDevices();
        Assert.Equal(2, removed);
        Assert.Empty(vault.ListDevices());

        var inbox = new IphoneFluent.Clipboard.ClipboardInboxWriter(_tempDir);
        File.WriteAllText(Path.Combine(inbox.InboxDirectory, "sample.txt"), "hello");
        Assert.Single(Directory.GetFiles(inbox.InboxDirectory));
        inbox.ClearInbox();
        Assert.Empty(Directory.GetFiles(inbox.InboxDirectory));

        var stepEx = new IphoneFluent.AppleProtocol.UsbSetupStepException("Enable Developer Mode", "Turn ON Developer Mode");
        Assert.Equal("Enable Developer Mode", stepEx.ActionTitle);
        Assert.Equal("Turn ON Developer Mode", stepEx.UserActionMessage);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
