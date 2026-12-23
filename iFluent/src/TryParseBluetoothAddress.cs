using System.Globalization;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using IphoneFluent.AppleProtocol.Services.Ancs;

namespace iFluent;

// Windows Bluetooth pairing for an iPhone discovered over USB.
// Handles Classic + BLE AssociationEndpoint pairing, CTKD settle, ANCS GATT readiness check, repair and unpair helpers.
public sealed partial class BluetoothPairing
{
    // Proses ini mengubah MAC Bluetooth (format apa pun yang mengandung 12 digit hex) menjadi angka 48-bit.
    public static bool TryParseBluetoothAddress(string? mac, out ulong address)
    {
        Trace.Step("src/TryParseBluetoothAddress.cs:16", "enter method");
        address = 0;
        if (string.IsNullOrWhiteSpace(mac))
        {
            Trace.Step("src/TryParseBluetoothAddress.cs:19", "enter if");
            return false;
        }

        Span<char> hex = stackalloc char[12];
        int count = 0;
        foreach (char c in mac)
        {
            Trace.Step("src/TryParseBluetoothAddress.cs:26", "enter foreach");
            if (Uri.IsHexDigit(c))
            {
                Trace.Step("src/TryParseBluetoothAddress.cs:28", "enter if");
                Trace.Step("src/TryParseBluetoothAddress.cs:29", "check if");
                if (count >= 12) return false;
                hex[count++] = c;
            }
        }

        return count == 12 && ulong.TryParse(hex, NumberStyles.HexNumber, null, out address);
    }
}
