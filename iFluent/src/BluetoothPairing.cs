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
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Action<string> _log;
    private readonly Action<string> _status;
    private readonly Func<Task>? _reconnectAncs;
    private readonly Func<bool>? _isAncsConnected;
    private readonly Func<bool>? _isPaused;
    private long _lastFailTickMs;
    private bool _disposed;

    public BluetoothPairing(
        Action<string> log,
        Action<string> status,
        Func<Task>? reconnectAncs = null,
        Func<bool>? isAncsConnected = null,
        Func<bool>? isPaused = null)
    {
        Trace.Step("src/BluetoothPairing.cs:28", "enter method");
        _log = log;
        _status = status;
        _reconnectAncs = reconnectAncs;
        _isAncsConnected = isAncsConnected;
        _isPaused = isPaused;
    }
}
