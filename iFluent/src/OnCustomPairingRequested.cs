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
    private void OnCustomPairingRequested(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
    {
        Trace.Step("src/OnCustomPairingRequested.cs:14", "enter method");
        switch (args.PairingKind)
        {
            case DevicePairingKinds.ConfirmOnly:
                Trace.Step("src/OnCustomPairingRequested.cs:17", "case case DevicePairingKinds.ConfirmOnly");
                args.Accept();
                break;
            case DevicePairingKinds.ConfirmPinMatch:
                Trace.Step("src/OnCustomPairingRequested.cs:20", "case case DevicePairingKinds.ConfirmPinMatch");
                if (!string.IsNullOrWhiteSpace(args.Pin))
                {
                    Trace.Step("src/OnCustomPairingRequested.cs:22", "enter if");
                    _status($"Confirm Bluetooth PIN {args.Pin} on iPhone...");
                    _log($"[BLE Pair] Confirm Bluetooth PIN {args.Pin} on iPhone.");
                }
                args.Accept();
                break;
            case DevicePairingKinds.DisplayPin:
                Trace.Step("src/OnCustomPairingRequested.cs:28", "case case DevicePairingKinds.DisplayPin");
                _log($"[BLE Pair] Enter Bluetooth PIN {args.Pin} on iPhone.");
                args.Accept();
                break;
            case DevicePairingKinds.ProvidePin:
                Trace.Step("src/OnCustomPairingRequested.cs:32", "case case DevicePairingKinds.ProvidePin");
                args.Accept(args.Pin);
                break;
        }
    }
}
