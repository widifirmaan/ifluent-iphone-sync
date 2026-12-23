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
    private async Task TryReconnectAncsAsync()
    {
        Trace.Step("src/TryReconnectAncsAsync.cs:14", "enter method");
        if (_reconnectAncs is not null && _isPaused?.Invoke() != true)
        {
            Trace.Step("src/TryReconnectAncsAsync.cs:16", "enter if");
            Trace.Step("src/TryReconnectAncsAsync.cs:17", "before await");
            await _reconnectAncs().ConfigureAwait(false);
        }
    }
}
