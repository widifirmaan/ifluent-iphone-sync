using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using IphoneFluent.AppleProtocol.Services.Ancs;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace IphoneFluent.App.Services;

public sealed class NotificationHistoryItem
{
    // Shared icon service: one cache dir and one in-flight set for every row.
    private static readonly AppIconService IconService = new();

    public required string Key { get; init; }
    public required uint NotificationUid { get; init; }
    public required string AppIdentifier { get; init; }
    public required string AppName { get; set; }
    public required string CategoryLabel { get; init; }
    public required string Title { get; set; }
    public required string Subtitle { get; set; }
    public required string Message { get; set; }
    public required string StatusLabel { get; set; }
    public required string TimeText { get; init; }
    public DateTimeOffset ReceivedAtUtc { get; init; }
    public string? PositiveActionLabel { get; set; }
    public string? NegativeActionLabel { get; set; }
    public bool IsRemoved { get; set; }

    private string? _iconPath;
    private ImageSource? _iconImage;

    // Never serialize the live BitmapImage back into the history JSON.
    [System.Text.Json.Serialization.JsonIgnore]
    public ImageSource? AppIconImage => _iconImage;

    [System.Text.Json.Serialization.JsonIgnore]
    public Visibility AppIconVisibility => _iconImage is not null ? Visibility.Visible : Visibility.Collapsed;

    [System.Text.Json.Serialization.JsonIgnore]
    public Visibility FallbackIconVisibility => _iconImage is null ? Visibility.Visible : Visibility.Collapsed;

    public void EnsureAppIcon(Action<NotificationHistoryItem, string> applyIconOnUi)
    {
        if (_iconImage is not null || string.IsNullOrWhiteSpace(AppIdentifier))
        {
            return;
        }
        if (IconService.GetCachedIconPath(AppIdentifier) is { } cached)
        {
            applyIconOnUi(this, cached);
            return;
        }
        if (IconService.HasNoIcon(AppIdentifier))
        {
            return;
        }
        IconService.EnsureIconAsync(AppIdentifier, path => applyIconOnUi(this, path));
    }

    public void ApplyIcon(string path)
    {
        _iconPath = path;
        _iconImage = AppIconService.LoadImage(path);
    }

    public string DisplayHeadline =>
        string.IsNullOrWhiteSpace(Subtitle) ? Title : $"{Title} — {Subtitle}";

    public Visibility PositiveVisibility =>
        !IsRemoved && !string.IsNullOrWhiteSpace(PositiveActionLabel)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility NegativeVisibility =>
        !IsRemoved && !string.IsNullOrWhiteSpace(NegativeActionLabel)
            ? Visibility.Visible
            : Visibility.Collapsed;
}

/// <summary>
/// Connects to an iPhone's Apple Notification Center Service (ANCS) over Windows Bluetooth LE
/// in parallel with Wi-Fi CoreDevice mirroring, maintaining a local persistent notification history.
/// </summary>
public sealed class AncsNotificationService : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static readonly TimeSpan HistoryRetentionPeriod = AncsRetentionPolicy.RetentionPeriod;
    private const int MaxHistorySafetyCap = 5000;

    private readonly DispatcherQueue _uiDispatcher;
    private readonly string _historyFilePath;
    private readonly object _historyFileSync = new();
    private readonly object _historySaveSync = new();
    private List<NotificationHistoryItem>? _latestHistorySnapshot;
    private bool _historySaveScheduled;
    private readonly AncsDataSourceAssembler _assembler = new();
    private readonly SemaphoreSlim _cpLock = new(1, 1);
    private readonly SemaphoreSlim _attachLock = new(1, 1);
    private readonly SemaphoreSlim _pairLock = new(1, 1);
    private readonly SemaphoreSlim _reconnectSignal = new(0, 1);
    private readonly ConcurrentDictionary<string, BluetoothLEDevice> _watchedBleDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<uint, AncsCategoryId> _uidCategories = new();
    private readonly ConcurrentDictionary<uint, AncsEventFlags> _uidFlags = new();
    private readonly ConcurrentDictionary<uint, AncsEventId> _uidEventIds = new();
    private static readonly AppIconService ToastIconCache = new();
    private readonly ConcurrentDictionary<string, string> _appDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["net.whatsapp.WhatsApp"] = "WhatsApp",
        ["net.whatsapp.WhatsAppSMB"] = "WhatsApp Business",
        ["com.apple.MobileSMS"] = "Messages",
        ["com.apple.mobilephone"] = "Phone",
        ["com.apple.facetime"] = "FaceTime",
        ["com.apple.mobilemail"] = "Mail",
        ["com.apple.mobilecal"] = "Calendar",
        ["com.apple.reminders"] = "Reminders",
        ["com.burbn.instagram"] = "Instagram",
        ["ph.telegra.Telegraph"] = "Telegram",
        ["com.google.Gmail"] = "Gmail",
        ["com.microsoft.Office.Outlook"] = "Outlook",
        ["com.atebits.Tweetie2"] = "X",
        ["com.hammerandchisel.discord"] = "Discord",
        ["com.zhiliaoapp.musically"] = "TikTok"
    };

    private DeviceWatcher? _watcher;
    private DeviceWatcher? _bleDeviceWatcher;
    private GattDeviceService? _service;
    private GattCharacteristic? _notifChar;
    private GattCharacteristic? _dataChar;
    private GattCharacteristic? _controlChar;
    private BluetoothLEDevice? _bleDevice;
    private CancellationTokenSource? _serviceCts;
    private Task? _autoReconnectTask;
    private string? _connectedServiceId;
    private string? _targetBluetoothMac;
    private string? _targetDeviceName;
    private int _consecutiveReconnectMisses;
    private int _autoRepairAttempted;
    private long _lastBlePairFailTickMs;
    private string _statusText = "Checking Bluetooth ANCS...";
    private volatile bool _autoConnectPaused;
    private volatile bool _isConnected;
    private volatile bool _disposed;

    public AncsNotificationService(DispatcherQueue uiDispatcher, string? baseDirectory = null)
    {
        _uiDispatcher = uiDispatcher;
        string root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IphoneFluent");
        Directory.CreateDirectory(root);
        _historyFilePath = Path.Combine(root, "notifications_history.json");
        LoadPersistedHistory();
        Items.CollectionChanged += (_, _) =>
        {
            if (!_suppressDayRefresh) RefreshDayFilter();
        };
        RefreshDayFilter();
    }

    private bool _suppressDayRefresh;

    public ObservableCollection<NotificationHistoryItem> Items { get; } = new();

    /// <summary>All stored notifications, newest first. The pager filters this by day.</summary>
    public ObservableCollection<NotificationHistoryItem> DayItems { get; } = new();

    private DateOnly? _selectedDay;
    private DateOnly _todaySnapshot = DateOnly.FromDateTime(DateTime.Now);

    /// <summary>Local day currently on screen. Null shows the latest day that has data.</summary>
    public DateOnly? SelectedDay
    {
        get => _selectedDay;
        set
        {
            DateOnly max = LatestDataDay() ?? _todaySnapshot;
            _selectedDay = value is null ? max : (value.Value > max ? max : value.Value);
            RefreshDayFilter();
            StatusChanged?.Invoke();
        }
    }

    public bool HasPreviousDay => _selectedDay is not null && _selectedDay.Value > EarliestDataDay();
    public bool HasNextDay => _selectedDay is not null && _selectedDay.Value < (LatestDataDay() ?? _todaySnapshot);
    public bool IsTodaySelected => _selectedDay == _todaySnapshot;

    public string SelectedDayLabel
    {
        get
        {
            int count = DayItems.Count;
            string day = (_selectedDay ?? _todaySnapshot) switch
            {
                var d when d == _todaySnapshot => "Today",
                var d when d == _todaySnapshot.AddDays(-1) => "Yesterday",
                var d => d.ToString("dddd, dd MMM yyyy", System.Globalization.CultureInfo.CurrentCulture)
            };
            return count == 0 ? $"{day} — no notifications" : $"{day} — {count} notification{(count == 1 ? "" : "s")}";
        }
    }

    /// <summary>Moves the pager back one day. Passes empty days quickly to the oldest day with data.</summary>
    public void ShowPreviousDay()
    {
        DateOnly current = _selectedDay ?? _todaySnapshot;
        var prev = AvailableDays().Where(d => d < current).OrderByDescending(d => d).Cast<DateOnly?>().FirstOrDefault();
        if (prev is not null)
        {
            SelectedDay = prev;
        }
    }

    /// <summary>Moves the pager forward one day. Passes empty days quickly to the newest day with data.</summary>
    public void ShowNextDay()
    {
        DateOnly current = _selectedDay ?? _todaySnapshot;
        var next = AvailableDays().Where(d => d > current).OrderBy(d => d).Cast<DateOnly?>().FirstOrDefault();
        if (next is not null)
        {
            SelectedDay = next;
        }
    }

    /// <summary>Returns the pager to the newest day (today if today has data, else the latest data day).</summary>
    public void ShowToday()
    {
        SelectedDay = LatestDataDay() ?? _todaySnapshot;
    }

    private List<DateOnly> AvailableDays() =>
        Items.Select(i => DateOnly.FromDateTime(i.ReceivedAtUtc.ToLocalTime().DateTime)).Distinct().ToList();

    private DateOnly? EarliestDataDay() => AvailableDays().OrderBy(d => d).Cast<DateOnly?>().FirstOrDefault();
    private DateOnly? LatestDataDay() => AvailableDays().OrderByDescending(d => d).Cast<DateOnly?>().FirstOrDefault();

    private void RefreshDayFilter()
    {
        if (_disposed)
        {
            return;
        }
        _todaySnapshot = DateOnly.FromDateTime(DateTime.Now);

        if (_selectedDay is null || Items.Count == 0)
        {
            _selectedDay = LatestDataDay() ?? _todaySnapshot;
        }
        else
        {
            DateOnly latest = LatestDataDay() ?? _todaySnapshot;
            if (_selectedDay.Value > latest)
            {
                _selectedDay = latest;
            }
        }

        if (DayItems.Count > 0 && Items.Count == 0)
        {
            DayItems.Clear();
            return;
        }

        var filtered = Items
            .Where(i => DateOnly.FromDateTime(i.ReceivedAtUtc.ToLocalTime().DateTime) == _selectedDay.Value)
            .OrderByDescending(i => i.ReceivedAtUtc)
            .ToList();

        DayItems.Clear();
        foreach (var item in filtered)
        {
            DayItems.Add(item);
        }
    }

    public string StatusText => _statusText;
    public bool IsConnected => _isConnected;

    public event Action? StatusChanged;
    public event Action<string>? LogMessage;
    public event Action<NotificationHistoryItem, string?, bool>? NewRealtimeNotificationReceived;
    public event Action<uint>? NotificationDismissed;

    public void SetTargetDeviceHint(string? bluetoothMac, string? deviceName, bool signalReconnect = true)
    {
        _targetBluetoothMac = string.IsNullOrWhiteSpace(bluetoothMac) ? null : bluetoothMac.Trim();
        _targetDeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
        if (_targetBluetoothMac is not null || _targetDeviceName is not null)
        {
            Interlocked.Exchange(ref _autoRepairAttempted, 0);
        }
        if (signalReconnect && !_autoConnectPaused && !_isConnected && !_disposed)
        {
            SignalAutoReconnect();
        }
    }

    /// <summary>
    /// Temporarily pauses background ANCS GATT attachment while USB provisioning is waiting for unplug,
    /// resuming automatically once USB disconnects.
    /// </summary>
    public void SetAutoConnectPaused(bool paused)
    {
        _autoConnectPaused = paused;
        if (!paused && !_isConnected && !_disposed)
        {
            SignalAutoReconnect();
        }
    }

    public Task StartAsync()
    {
        if (_disposed || _watcher is not null || _bleDeviceWatcher is not null || _serviceCts is not null)
        {
            return Task.CompletedTask;
        }
        EnsureIconsForAll();
        try
        {
            _serviceCts = new CancellationTokenSource();

            string selector = GattDeviceService.GetDeviceSelectorFromUuid(AncsGuids.Service);
            _watcher = DeviceInformation.CreateWatcher(selector);
            _watcher.Added += async (_, dev) =>
            {
                try
                {
                    if (_autoConnectPaused)
                    {
                        return;
                    }
                    await TryAttachByServiceInfoAsync(dev).ConfigureAwait(false);
                }
                catch
                {
                }
            };
            _watcher.Updated += (_, _) =>
            {
                if (!_autoConnectPaused && !_isConnected && !_disposed)
                {
                    SignalAutoReconnect();
                }
            };
            _watcher.Removed += (watcherSender, args) =>
            {
                if (string.Equals(_connectedServiceId, args.Id, StringComparison.OrdinalIgnoreCase))
                {
                    // CleanupGatt touches GATT state shared with Attach/Disconnect; run it under
                    // _attachLock instead of mutating and disposing from the watcher thread.
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await _attachLock.WaitAsync().ConfigureAwait(false);
                            try
                            {
                                if (!string.Equals(_connectedServiceId, args.Id, StringComparison.OrdinalIgnoreCase))
                                {
                                    return;
                                }
                                CleanupGatt();
                                SetStatus(false, "iPhone Bluetooth ANCS disconnected. Auto-reconnecting...");
                            }
                            finally
                            {
                                _attachLock.Release();
                            }
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                        if (!_autoConnectPaused && !_disposed)
                        {
                            SignalAutoReconnect();
                        }
                    });
                }
            };
            _watcher.Start();

            // Watch paired BLE devices directly so link wakes reconnect ANCS even when
            // Windows hasn't refreshed the GATT service interface watcher yet.
            string bleSelector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            _bleDeviceWatcher = DeviceInformation.CreateWatcher(bleSelector);
            _bleDeviceWatcher.Added += async (_, dev) =>
            {
                try
                {
                    await TrackPairedBleDeviceAsync(dev.Id).ConfigureAwait(false);
                    if (!_autoConnectPaused && !_isConnected && !_disposed)
                    {
                        SignalAutoReconnect();
                    }
                }
                catch
                {
                }
            };
            _bleDeviceWatcher.Updated += async (_, args) =>
            {
                try
                {
                    await TrackPairedBleDeviceAsync(args.Id).ConfigureAwait(false);
                    if (!_autoConnectPaused && !_isConnected && !_disposed)
                    {
                        SignalAutoReconnect();
                    }
                }
                catch
                {
                }
            };
            _bleDeviceWatcher.Removed += (_, args) =>
            {
                if (_watchedBleDevices.TryRemove(args.Id, out var ble))
                {
                    ble.ConnectionStatusChanged -= OnWatchedBleConnectionStatusChanged;
                    ble.Dispose();
                }
            };
            _bleDeviceWatcher.Start();

            _autoReconnectTask = Task.Run(() => RunAutoReconnectLoopAsync(_serviceCts.Token));
        }
        catch (Exception ex)
        {
            if (_watcher is not null)
            {
                try { _watcher.Stop(); } catch { }
                _watcher = null;
            }
            if (_bleDeviceWatcher is not null)
            {
                try { _bleDeviceWatcher.Stop(); } catch { }
                _bleDeviceWatcher = null;
            }
            _serviceCts?.Dispose();
            _serviceCts = null;
            SetStatus(false, $"Bluetooth ANCS unavailable: {ex.Message}");
            LogMessage?.Invoke($"[ANCS] Watcher startup error: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    private void SignalAutoReconnect()
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            if (_reconnectSignal.CurrentCount == 0)
            {
                _reconnectSignal.Release();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SemaphoreFullException)
        {
        }
    }

    // One Bluetooth repair per target per cooldown. Without the cooldown a single failed
    // repair left ANCS dead until the app restarted.
    private const long AutoRepairCooldownMs = 60_000;
    private long _lastAutoRepairTickMs;

    private bool TryBeginAutoRepair()
    {
        long last = Interlocked.Read(ref _lastAutoRepairTickMs);
        long now = Environment.TickCount64;
        if (last != 0 && now - last < AutoRepairCooldownMs)
        {
            return false;
        }
        if (Interlocked.CompareExchange(ref _autoRepairAttempted, 1, 0) != 0)
        {
            return false;
        }
        Interlocked.Exchange(ref _lastAutoRepairTickMs, now);
        return true;
    }

    private async Task RunAutoReconnectLoopAsync(CancellationToken ct)
    {
        try
        {
            // Give the radio / watchers a brief beat to finish enumerating on cold launch, then attach right away.
            await Task.Delay(250, ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested && !_disposed)
            {
                if (!_autoConnectPaused)
                {
                    if (!_isConnected)
                    {
                        if ((!string.IsNullOrWhiteSpace(_targetBluetoothMac) || !string.IsNullOrWhiteSpace(_targetDeviceName)) &&
                            TryBeginAutoRepair())
                        {
                            bool repaired = await ReconnectAndRepairIfMissingAsync(ct).ConfigureAwait(false);
                            if (!repaired)
                            {
                                // Let the one-shot repair retry after cooldown instead of staying dead forever.
                                Interlocked.Exchange(ref _autoRepairAttempted, 0);
                            }
                        }
                        else
                        {
                            await ReconnectAsync().ConfigureAwait(false);
                        }
                        _consecutiveReconnectMisses = _isConnected ? 0 : Math.Min(_consecutiveReconnectMisses + 1, 100);
                    }
                    else
                    {
                        _consecutiveReconnectMisses = 0;
                        if (_bleDevice?.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                        {
                            SetStatus(false, $"Waiting for {_bleDevice.Name} BLE link to resume...");
                            await ReconnectAsync().ConfigureAwait(false);
                        }
                    }
                }

                TimeSpan wait = _isConnected
                    ? TimeSpan.FromSeconds(15)
                    : (_consecutiveReconnectMisses < 4
                        ? TimeSpan.FromSeconds(3.5)
                        : (_watchedBleDevices.IsEmpty && _targetBluetoothMac is null
                            ? TimeSpan.FromSeconds(12)
                            : TimeSpan.FromSeconds(7)));

                await _reconnectSignal.WaitAsync(wait, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task TrackPairedBleDeviceAsync(string deviceId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(deviceId) || _watchedBleDevices.ContainsKey(deviceId))
        {
            return;
        }

        try
        {
            var ble = await BluetoothLEDevice.FromIdAsync(deviceId);
            if (ble is null || _disposed)
            {
                ble?.Dispose();
                return;
            }

            if (_watchedBleDevices.TryAdd(deviceId, ble))
            {
                if (_disposed)
                {
                    // DisposeAsync's drain loop may have already run; do not leak past disposal.
                    if (_watchedBleDevices.TryRemove(deviceId, out _))
                    {
                        ble.Dispose();
                    }
                    return;
                }
                ble.ConnectionStatusChanged += OnWatchedBleConnectionStatusChanged;
            }
            else
            {
                ble.Dispose();
            }
        }
        catch
        {
        }
    }

    private void OnWatchedBleConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (_disposed || _autoConnectPaused)
        {
            return;
        }
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Connected && !_isConnected)
        {
            SignalAutoReconnect();
        }
    }

    /// <summary>
    /// Ensures Windows Bluetooth Classic/LE pairing for the iPhone during initial USB pairing
    /// so ANCS notifications and Bluetooth auto-connect work cleanly without requiring manual Settings setup.
    /// Uses instant Lockdown BluetoothAddress AssociationEndpoint resolution plus short active BLE scan fallback.
    /// </summary>
    public async Task<bool> EnsureBluetoothPairedAsync(
        string? bluetoothMac,
        string? deviceName,
        CancellationToken ct = default,
        bool connectAfterPair = true)
    {
        if (_disposed)
        {
            return false;
        }

        await _pairLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return false;
            }

            if (await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false))
            {
                if (connectAfterPair && !_autoConnectPaused)
                {
                    await ReconnectAsync().ConfigureAwait(false);
                }
                return true;
            }

            long lastFail = Interlocked.Read(ref _lastBlePairFailTickMs);
            if (lastFail > 0 && Environment.TickCount64 - lastFail < 8000)
            {
                return false;
            }

            DeviceInformation? classicAep = null;
            DeviceInformation? bleAep = null;

            if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
            {
                classicAep = await TryGetClassicAepByAddressAsync(btAddr, ct).ConfigureAwait(false);
                bleAep = await TryGetBleAepByAddressAsync(btAddr, ct).ConfigureAwait(false);
            }

            if (bleAep is null && !string.IsNullOrWhiteSpace(deviceName))
            {
                bleAep = await ScanUnpairedBleAepByNameAsync(deviceName, TimeSpan.FromMilliseconds(3500), ct)
                    .ConfigureAwait(false);
            }

            bool pairedAny = false;
            if (bleAep is not null)
            {
                if (bleAep.Pairing.IsPaired)
                {
                    pairedAny = true;
                }
                else if (bleAep.Pairing.CanPair)
                {
                    pairedAny = await PairEndpointWithFallbacksAsync(bleAep, btAddr: 0, isClassic: false, "BLE", ct).ConfigureAwait(false);
                }
            }

            bool needClassic = !pairedAny || !await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false);
            if (needClassic && classicAep is not null)
            {
                if (classicAep.Pairing.IsPaired)
                {
                    LogMessage?.Invoke($"[BLE Pair] Classic Bluetooth already paired to {classicAep.Name}.");
                    pairedAny = true;
                }
                else if (classicAep.Pairing.CanPair)
                {
                    TryParseBluetoothAddress(bluetoothMac, out ulong parsedAddr);
                    if (await PairEndpointWithFallbacksAsync(classicAep, parsedAddr, isClassic: true, "Classic", ct).ConfigureAwait(false))
                    {
                        pairedAny = true;
                    }
                }
            }

            if (pairedAny)
            {
                Interlocked.Exchange(ref _lastBlePairFailTickMs, 0);
                // Allow Windows CTKD (Cross-Transport Key Derivation) up to ~2.8s to materialize
                // the companion BLE ANCS endpoint after Classic pairing completes.
                for (int i = 0; i < 7; i++)
                {
                    if (await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false))
                    {
                        if (connectAfterPair && !_autoConnectPaused)
                        {
                            await ReconnectAsync().ConfigureAwait(false);
                        }
                        return true;
                    }
                    await Task.Delay(400, ct).ConfigureAwait(false);
                }

                // If Classic paired via CTKD didn't auto-expose LE yet, scan LE and pair explicitly if unpaired.
                if (!string.IsNullOrWhiteSpace(deviceName))
                {
                    DeviceInformation? lateBle = await ScanUnpairedBleAepByNameAsync(deviceName, TimeSpan.FromMilliseconds(3200), ct)
                        .ConfigureAwait(false);
                    if (lateBle is { Pairing: { IsPaired: false, CanPair: true } })
                    {
                        await PairEndpointWithFallbacksAsync(lateBle, btAddr: 0, isClassic: false, "BLE", ct).ConfigureAwait(false);
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    }
                }

                if (connectAfterPair && !_autoConnectPaused)
                {
                    await ReconnectAsync().ConfigureAwait(false);
                    return _isConnected || await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false);
                }
                return pairedAny || await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false);
            }

            Interlocked.Exchange(ref _lastBlePairFailTickMs, Environment.TickCount64);
            LogMessage?.Invoke("[BLE Pair] No pairable Bluetooth endpoint reached yet (ensure Bluetooth is ON on iPhone and Windows).");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[BLE Pair] Automatic pairing skipped: {ex.Message}");
        }
        finally
        {
            try { _pairLock.Release(); } catch (ObjectDisposedException) { }
        }

        return false;
    }

    /// <summary>
    /// Reconnects ANCS GATT, and if Windows no longer holds a Bluetooth pairing for a saved iPhone
    /// (e.g. removed from Windows Settings while still paired in the app), repairs BLE pairing automatically.
    /// </summary>
    public async Task<bool> ReconnectAndRepairIfMissingAsync(CancellationToken ct = default)
    {
        if (_disposed || _autoConnectPaused)
        {
            return false;
        }

        await ReconnectAsync().ConfigureAwait(false);
        if (_isConnected || _disposed)
        {
            return _isConnected;
        }

        if (string.IsNullOrWhiteSpace(_targetBluetoothMac) && string.IsNullOrWhiteSpace(_targetDeviceName))
        {
            return false;
        }

        if (!await HasPairedDeviceRecordInWindowsAsync(_targetBluetoothMac, _targetDeviceName, ct).ConfigureAwait(false))
        {
            LogMessage?.Invoke($"[BLE Pair] Windows Bluetooth pairing missing for '{_targetDeviceName ?? _targetBluetoothMac}'; repairing BLE...");
            return await EnsureBluetoothPairedAsync(_targetBluetoothMac, _targetDeviceName, ct).ConfigureAwait(false);
        }

        return _isConnected;
    }

    private static async Task<bool> HasPairedDeviceRecordInWindowsAsync(string? bluetoothMac, string? deviceName, CancellationToken ct)
    {
        if (await HasPairedAncsServiceAsync(deviceName, bluetoothMac).ConfigureAwait(false))
        {
            return true;
        }

        if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
        {
            DeviceInformation? bleAep = await TryGetBleAepByAddressAsync(btAddr, ct).ConfigureAwait(false);
            if (bleAep?.Pairing?.IsPaired == true)
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            try
            {
                var foundBle = await DeviceInformation
                    .FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true))
                    .AsTask(ct)
                    .ConfigureAwait(false);
                if (foundBle.Any(d =>
                    string.Equals(d.Name.Trim(), deviceName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    d.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    private static async Task<bool> HasPairedAncsServiceAsync(string? deviceName, string? bluetoothMac = null)
    {
        try
        {
            string ancsSelector = GattDeviceService.GetDeviceSelectorFromUuid(AncsGuids.Service);
            var existingServices = await DeviceInformation.FindAllAsync(ancsSelector);
            if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
            {
                string macHex = btAddr.ToString("x12", System.Globalization.CultureInfo.InvariantCulture);
                string macColon = string.Join(':',
                    Enumerable.Range(0, 6).Select(i => macHex.Substring(i * 2, 2)));
                if (existingServices.Any(s =>
                    s.Id.Contains(macColon, StringComparison.OrdinalIgnoreCase) ||
                    s.Id.Replace(":", "", StringComparison.Ordinal).Contains(macHex, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                try
                {
                    using var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr);
                    if (ble?.DeviceInformation?.Pairing?.IsPaired == true)
                    {
                        var res = await ble.GetGattServicesForUuidAsync(AncsGuids.Service, BluetoothCacheMode.Cached);
                        if (res?.Status == GattCommunicationStatus.Success && res.Services.Count > 0)
                        {
                            foreach (var s in res.Services) { s.Dispose(); }
                            return true;
                        }
                    }
                }
                catch
                {
                }
                return false;
            }

            return existingServices.Count > 0 &&
                (string.IsNullOrWhiteSpace(deviceName) ||
                 existingServices.Any(s => string.Equals(s.Name.Trim(), deviceName.Trim(), StringComparison.OrdinalIgnoreCase)
                    || s.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase)));
        }
        catch
        {
            return false;
        }
    }

    private static async Task<DeviceInformation?> TryGetClassicAepByAddressAsync(ulong btAddr, CancellationToken ct)
    {
        try
        {
            using var classic = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
            if (classic is null || string.IsNullOrWhiteSpace(classic.DeviceId))
            {
                return null;
            }
            return await DeviceInformation
                .CreateFromIdAsync(classic.DeviceId, Array.Empty<string>(), DeviceInformationKind.AssociationEndpoint)
                .AsTask(ct)
                .ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<DeviceInformation?> TryGetBleAepByAddressAsync(ulong btAddr, CancellationToken ct)
    {
        try
        {
            using var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
            if (ble is null || string.IsNullOrWhiteSpace(ble.DeviceId))
            {
                return null;
            }
            return await DeviceInformation
                .CreateFromIdAsync(ble.DeviceId, Array.Empty<string>(), DeviceInformationKind.AssociationEndpoint)
                .AsTask(ct)
                .ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<DeviceInformation?> ScanUnpairedBleAepByNameAsync(string deviceName, TimeSpan timeout, CancellationToken ct)
    {
        string target = deviceName.Trim();
        if (string.IsNullOrEmpty(target))
        {
            return null;
        }

        var foundAddrTcs = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        BluetoothLEAdvertisementWatcher? watcher = null;
        try
        {
            watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            watcher.Received += (_, args) =>
            {
                string? local = args.Advertisement?.LocalName;
                if (!string.IsNullOrWhiteSpace(local) &&
                    (string.Equals(local.Trim(), target, StringComparison.OrdinalIgnoreCase) ||
                     local.Contains(target, StringComparison.OrdinalIgnoreCase)))
                {
                    foundAddrTcs.TrySetResult(args.BluetoothAddress);
                }
            };
            watcher.Start();

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            delayCts.CancelAfter(timeout);
            using (delayCts.Token.Register(() => foundAddrTcs.TrySetCanceled()))
            {
                ulong addr = await foundAddrTcs.Task.ConfigureAwait(false);
                return await TryGetBleAepByAddressAsync(addr, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (watcher is not null)
            {
                try { watcher.Stop(); } catch { }
            }
        }
    }

    private async Task<bool> PairEndpointWithFallbacksAsync(
        DeviceInformation aep,
        ulong btAddr,
        bool isClassic,
        string transportLabel,
        CancellationToken ct)
    {
        LogMessage?.Invoke($"[BLE Pair] Initiating {transportLabel} Bluetooth pairing with '{aep.Name}'...");
        var custom = aep.Pairing.Custom;
        custom.PairingRequested += OnCustomPairingRequested;
        try
        {
            using var pairCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pairCts.CancelAfter(TimeSpan.FromSeconds(20));
            const DevicePairingKinds kinds = DevicePairingKinds.ConfirmOnly
                | DevicePairingKinds.ConfirmPinMatch
                | DevicePairingKinds.DisplayPin
                | DevicePairingKinds.ProvidePin;

            DevicePairingResult res = await custom.PairAsync(kinds, DevicePairingProtectionLevel.EncryptionAndAuthentication)
                .AsTask(pairCts.Token)
                .ConfigureAwait(false);

            if (res.Status == DevicePairingResultStatus.ProtectionLevelCouldNotBeMet)
            {
                await Task.Delay(600, pairCts.Token).ConfigureAwait(false);
                res = await custom.PairAsync(kinds, DevicePairingProtectionLevel.Encryption)
                    .AsTask(pairCts.Token)
                    .ConfigureAwait(false);
            }

            if (res.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)
            {
                LogMessage?.Invoke($"[BLE Pair] {transportLabel} pairing succeeded for '{aep.Name}': {res.Status}");
                return true;
            }

            LogMessage?.Invoke($"[BLE Pair] {transportLabel} custom pairing returned {res.Status}; waiting for BT stack settle before OS pairing...");
            await Task.Delay(950, pairCts.Token).ConfigureAwait(false);

            DeviceInformation? freshAep = btAddr != 0
                ? (isClassic
                    ? await TryGetClassicAepByAddressAsync(btAddr, pairCts.Token).ConfigureAwait(false)
                    : await TryGetBleAepByAddressAsync(btAddr, pairCts.Token).ConfigureAwait(false))
                : aep;
            freshAep ??= aep;

            DevicePairingResult fallback = await freshAep.Pairing.PairAsync()
                .AsTask(pairCts.Token)
                .ConfigureAwait(false);

            if (fallback.Status == DevicePairingResultStatus.OperationAlreadyInProgress)
            {
                await Task.Delay(1200, pairCts.Token).ConfigureAwait(false);
                freshAep = btAddr != 0 && isClassic
                    ? (await TryGetClassicAepByAddressAsync(btAddr, pairCts.Token).ConfigureAwait(false) ?? freshAep)
                    : freshAep;
                fallback = await freshAep.Pairing.PairAsync()
                    .AsTask(pairCts.Token)
                    .ConfigureAwait(false);
            }

            if (fallback.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)
            {
                LogMessage?.Invoke($"[BLE Pair] {transportLabel} OS pairing succeeded for '{freshAep.Name}': {fallback.Status}");
                return true;
            }

            if (fallback.Status == DevicePairingResultStatus.AuthenticationFailure || res.Status == DevicePairingResultStatus.AuthenticationFailure)
            {
                SetStatus(false, "Bluetooth auth rejected by iPhone. If this PC is listed under iPhone Settings -> Bluetooth, tap Forget This Device, then Reconnect.");
            }
            LogMessage?.Invoke($"[BLE Pair] {transportLabel} fallback pairing result for '{freshAep.Name}': {fallback.Status}");
            return false;
        }
        finally
        {
            custom.PairingRequested -= OnCustomPairingRequested;
        }
    }

    private void OnCustomPairingRequested(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
    {
        switch (args.PairingKind)
        {
            case DevicePairingKinds.ConfirmOnly:
                args.Accept();
                break;
            case DevicePairingKinds.ConfirmPinMatch:
                if (!string.IsNullOrWhiteSpace(args.Pin))
                {
                    SetStatus(false, $"Confirm Bluetooth PIN {args.Pin} on iPhone...");
                    LogMessage?.Invoke($"[BLE Pair] Confirm Bluetooth PIN {args.Pin} on iPhone.");
                }
                args.Accept();
                break;
            case DevicePairingKinds.DisplayPin:
                LogMessage?.Invoke($"[BLE Pair] Enter Bluetooth PIN {args.Pin} on iPhone.");
                args.Accept();
                break;
            case DevicePairingKinds.ProvidePin:
                args.Accept(args.Pin);
                break;
        }
    }

    internal static bool TryParseBluetoothAddress(string? mac, out ulong address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(mac))
        {
            return false;
        }

        Span<char> hex = stackalloc char[12];
        int count = 0;
        foreach (char c in mac)
        {
            if (Uri.IsHexDigit(c))
            {
                if (count >= 12) return false;
                hex[count++] = c;
            }
        }

        return count == 12 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out address);
    }

    public Task DisconnectAsync() => DisconnectLockedAsync();

    private async Task DisconnectLockedAsync()
    {
        // Bounded wait during shutdown: a stuck GATT attach must not hang Dispose forever.
        if (_disposed)
        {
            if (!await _attachLock.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false))
            {
                return;
            }
        }
        else
        {
            await _attachLock.WaitAsync().ConfigureAwait(false);
        }
        try
        {
            await DisconnectInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            try { _attachLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task DisconnectInternalAsync()
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            if (_notifChar is not null)
            {
                try
                {
                    await _notifChar.WriteClientCharacteristicConfigurationDescriptorAsync(
                            GattClientCharacteristicConfigurationDescriptorValue.None)
                        .AsTask(timeoutCts.Token)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            }
            if (_dataChar is not null)
            {
                try
                {
                    await _dataChar.WriteClientCharacteristicConfigurationDescriptorAsync(
                            GattClientCharacteristicConfigurationDescriptorValue.None)
                        .AsTask(timeoutCts.Token)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        CleanupGatt();
        SetStatus(false, "iPhone Bluetooth ANCS disconnected.");
    }

    public async Task ReconnectAsync()
    {
        if (_disposed || _autoConnectPaused)
        {
            return;
        }

        await _attachLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                string selector = GattDeviceService.GetDeviceSelectorFromUuid(AncsGuids.Service);
                var devices = await DeviceInformation.FindAllAsync(selector);
                var orderedDevices = PrioritizeMatchingDevices(devices);

                foreach (DeviceInformation dev in orderedDevices)
                {
                    if (await TryAttachByServiceInfoLockedAsync(dev).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                // Fallback: actively query ANCS GATT on paired BLE devices (and optional stored BT MAC)
                // because Windows often keeps paired iPhones sleeping until GATT services are requested directly.
                if (await TryAttachViaPairedBleDevicesLockedAsync().ConfigureAwait(false))
                {
                    return;
                }

                if (devices.Count == 0 && _watchedBleDevices.IsEmpty)
                {
                    SetStatus(false, "No paired iPhone Bluetooth ANCS found. Plug USB once or pair in Windows Bluetooth settings.");
                }
            }
            catch (Exception ex)
            {
                SetStatus(false, $"ANCS scan error: {ex.Message}");
                LogMessage?.Invoke($"[ANCS] Scan failed: {ex.Message}");
            }
        }
        finally
        {
            _attachLock.Release();
        }
    }

    private IEnumerable<DeviceInformation> PrioritizeMatchingDevices(IReadOnlyList<DeviceInformation> devices)
    {
        string? targetName = _targetDeviceName;
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return devices;
        }
        return devices.OrderByDescending(d =>
            !string.IsNullOrWhiteSpace(d.Name) &&
            (string.Equals(d.Name.Trim(), targetName, StringComparison.OrdinalIgnoreCase) ||
             d.Name.Contains(targetName, StringComparison.OrdinalIgnoreCase)));
    }

    private async Task<bool> TryAttachViaPairedBleDevicesLockedAsync()
    {
        var bleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var foundBle = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
            foreach (var di in PrioritizeMatchingDevices(foundBle))
            {
                bleIds.Add(di.Id);
                await TrackPairedBleDeviceAsync(di.Id).ConfigureAwait(false);
            }
        }
        catch
        {
        }

        foreach (string id in bleIds)
        {
            if (_disposed) return false;
            if (_watchedBleDevices.TryGetValue(id, out var cachedBle) &&
                await TryAttachFromBleDeviceLockedAsync(cachedBle).ConfigureAwait(false))
            {
                return true;
            }
        }

        if (TryParseBluetoothAddress(_targetBluetoothMac, out ulong btAddr))
        {
            try
            {
                using var macCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                using var byMac = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr).AsTask(macCts.Token).ConfigureAwait(false);
                if (byMac is not null &&
                    byMac.DeviceInformation?.Pairing?.IsPaired == true &&
                    await TryAttachFromBleDeviceLockedAsync(byMac).ConfigureAwait(false))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    private async Task<bool> TryAttachFromBleDeviceLockedAsync(BluetoothLEDevice ble)
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            using var gattCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            GattDeviceServicesResult? res = await ble.GetGattServicesForUuidAsync(AncsGuids.Service, BluetoothCacheMode.Uncached)
                .AsTask(gattCts.Token)
                .ConfigureAwait(false);
            if (res?.Status != GattCommunicationStatus.Success || res.Services.Count == 0)
            {
                res = await ble.GetGattServicesForUuidAsync(AncsGuids.Service, BluetoothCacheMode.Cached)
                    .AsTask(gattCts.Token)
                    .ConfigureAwait(false);
            }
            if (res?.Status != GattCommunicationStatus.Success || res.Services.Count == 0)
            {
                return false;
            }

            GattDeviceService svc = res.Services[0];
            for (int i = 1; i < res.Services.Count; i++)
            {
                res.Services[i].Dispose();
            }
            return await AttachGattServiceCoreLockedAsync(
                svc,
                string.IsNullOrWhiteSpace(ble.Name) ? "iPhone" : ble.Name,
                svc.DeviceId).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    public async Task PerformActionAsync(uint notificationUid, AncsActionId actionId)
    {
        var controlChar = _controlChar;
        if (_disposed || controlChar is null || !_isConnected)
        {
            return;
        }

        byte[] payload = AncsCodec.BuildPerformNotificationAction(notificationUid, actionId);
        await _cpLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !_isConnected) return;
            await controlChar.WriteValueWithResultAsync(payload.AsBuffer(), GattWriteOption.WriteWithResponse);
            LogMessage?.Invoke($"[ANCS] Sent {actionId} action for UID={notificationUid}.");
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[ANCS] Action failed: {ex.Message}");
        }
        finally
        {
            try { _cpLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public void ClearHistory() => _ = ClearHistoryAsync(deleteFiles: true);

    public async Task ClearHistoryAsync(bool deleteFiles = true)
    {
        if (deleteFiles)
        {
            // A pending debounced save would otherwise rewrite the pre-clear snapshot 150 ms later.
            lock (_historySaveSync)
            {
                Interlocked.Increment(ref _historyGeneration);
                _latestHistorySnapshot = null;
                _historySaveScheduled = false;
            }
            DeletePersistedHistoryFiles();
        }
        _uidCategories.Clear();
        _uidFlags.Clear();
        _uidEventIds.Clear();
        _assembler.Reset();

        await RunOnUiAsync(() =>
        {
            Items.Clear();
            DayItems.Clear();
            _selectedDay = null;
            RefreshDayFilter();
            if (!deleteFiles)
            {
                SavePersistedHistory();
            }
            StatusChanged?.Invoke();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Disconnects BLE ANCS, clears all in-memory and persisted notification history,
    /// and unpairs matching Windows Bluetooth LE / Classic endpoints for this iPhone.
    /// </summary>
    public Task ForgetDeviceAsync(string? bluetoothMac, string? deviceName, CancellationToken ct = default) =>
        ResetAndUnpairTargetsAsync(
            new[] { (bluetoothMac, deviceName) },
            clearHistory: true,
            statusMessage: "Bluetooth unpaired and notifications cleared.",
            ct: ct);

    /// <summary>
    /// Clears notification history/state and unpairs Windows Bluetooth Classic/LE endpoints for all provided targets,
    /// without touching unrelated Bluetooth peripherals.
    /// </summary>
    public async Task ResetAndUnpairTargetsAsync(
        IEnumerable<(string? BluetoothMac, string? DeviceName)> targets,
        bool clearHistory = true,
        string? statusMessage = null,
        CancellationToken ct = default)
    {
        if (_disposed)
        {
            return;
        }

        await _attachLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            string? activeBleDevId = _bleDevice?.DeviceId;
            string? activeBleName = _bleDevice?.Name;

            _targetBluetoothMac = null;
            _targetDeviceName = null;
            Interlocked.Exchange(ref _autoRepairAttempted, 0);
            Interlocked.Exchange(ref _lastBlePairFailTickMs, 0);

            await DisconnectInternalAsync().ConfigureAwait(false);
            foreach (var kv in _watchedBleDevices.ToArray())
            {
                if (_watchedBleDevices.TryRemove(kv.Key, out var watchedBle))
                {
                    try { watchedBle.ConnectionStatusChanged -= OnWatchedBleConnectionStatusChanged; } catch { }
                    try { watchedBle.Dispose(); } catch { }
                }
            }

            if (clearHistory)
            {
                await ClearHistoryAsync(deleteFiles: true).ConfigureAwait(false);
            }

            // Allow Windows Bluetooth GATT stack a short settle window after MaintainConnection/Dispose
            // before invoking DeviceInformationPairing.UnpairAsync().
            try { await Task.Delay(120, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }

            var mergedEndpoints = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
            bool anyTarget = false;
            foreach (var (mac, name) in targets)
            {
                anyTarget = true;
                string? effectiveName = !string.IsNullOrWhiteSpace(name) ? name : activeBleName;
                var list = await ResolvePairedBluetoothEndpointsAsync(activeBleDevId, mac, effectiveName, ct)
                    .ConfigureAwait(false);
                foreach (var aep in list)
                {
                    mergedEndpoints[aep.Id] = aep;
                }
            }

            if (!anyTarget && !string.IsNullOrWhiteSpace(activeBleDevId))
            {
                var list = await ResolvePairedBluetoothEndpointsAsync(activeBleDevId, null, activeBleName, ct)
                    .ConfigureAwait(false);
                foreach (var aep in list)
                {
                    mergedEndpoints[aep.Id] = aep;
                }
            }

            foreach (DeviceInformation aep in mergedEndpoints.Values)
            {
                if (!aep.Pairing.IsPaired)
                {
                    continue;
                }

                try
                {
                    using var unpairCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    unpairCts.CancelAfter(TimeSpan.FromSeconds(10));
                    DeviceUnpairingResult res = await aep.Pairing.UnpairAsync()
                        .AsTask(unpairCts.Token)
                        .ConfigureAwait(false);
                    LogMessage?.Invoke($"[BLE Pair] Unpaired '{aep.Name}' ({aep.Id}): {res.Status}");
                }
                catch (Exception ex)
                {
                    LogMessage?.Invoke($"[BLE Pair] Unpair error for '{aep.Name}': {ex.Message}");
                }
            }

            if (!string.IsNullOrWhiteSpace(statusMessage))
            {
                SetStatus(false, statusMessage);
            }
        }
        finally
        {
            _attachLock.Release();
        }
    }

    private static async Task<List<DeviceInformation>> ResolvePairedBluetoothEndpointsAsync(
        string? activeBleDeviceId,
        string? bluetoothMac,
        string? deviceName,
        CancellationToken ct)
    {
        var byId = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);

        static async Task TryAddAepByIdAsync(Dictionary<string, DeviceInformation> map, string? id, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(id) || map.ContainsKey(id))
            {
                return;
            }
            try
            {
                DeviceInformation? aep = await DeviceInformation
                    .CreateFromIdAsync(id, Array.Empty<string>(), DeviceInformationKind.AssociationEndpoint)
                    .AsTask(token)
                    .ConfigureAwait(false);
                if (aep is not null)
                {
                    map[aep.Id] = aep;
                }
            }
            catch
            {
            }
        }

        await TryAddAepByIdAsync(byId, activeBleDeviceId, ct).ConfigureAwait(false);

        string? normalizedMacHex = null;
        string? normalizedMacColon = null;
        if (TryParseBluetoothAddress(bluetoothMac, out ulong btAddr))
        {
            normalizedMacHex = btAddr.ToString("x12", System.Globalization.CultureInfo.InvariantCulture);
            normalizedMacColon = string.Join(':',
                Enumerable.Range(0, 6).Select(i => normalizedMacHex.Substring(i * 2, 2)));

            try
            {
                using var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
                await TryAddAepByIdAsync(byId, ble?.DeviceId, ct).ConfigureAwait(false);
            }
            catch
            {
            }

            try
            {
                using var classic = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
                await TryAddAepByIdAsync(byId, classic?.DeviceId, ct).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        string? trimmedName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
        string[] selectors =
        [
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
            BluetoothDevice.GetDeviceSelectorFromPairingState(true)
        ];

        foreach (string selector in selectors)
        {
            try
            {
                var found = await DeviceInformation.FindAllAsync(selector).AsTask(ct).ConfigureAwait(false);
                foreach (DeviceInformation di in found)
                {
                    bool macMatch = (normalizedMacColon is not null && di.Id.Contains(normalizedMacColon, StringComparison.OrdinalIgnoreCase))
                        || (normalizedMacHex is not null && di.Id.Replace(":", "", StringComparison.Ordinal).Contains(normalizedMacHex, StringComparison.OrdinalIgnoreCase));
                    bool nameMatch = trimmedName is not null
                        && !string.IsNullOrWhiteSpace(di.Name)
                        && string.Equals(di.Name.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase);

                    if (macMatch || nameMatch)
                    {
                        await TryAddAepByIdAsync(byId, di.Id, ct).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
            }
        }

        return byId.Values.ToList();
    }

    private async Task<bool> TryAttachByServiceInfoAsync(DeviceInformation devInfo)
    {
        if (_disposed)
        {
            return false;
        }

        await _attachLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await TryAttachByServiceInfoLockedAsync(devInfo).ConfigureAwait(false);
        }
        finally
        {
            try { _attachLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task<bool> TryAttachByServiceInfoLockedAsync(DeviceInformation devInfo)
    {
        if (_disposed)
        {
            return false;
        }

        // A second service interface (e.g. another selector match) must never tear down a
        // healthy live ANCS subscription; only the disconnect paths own cleanup.
        if (_isConnected)
        {
            return true;
        }

        CleanupGatt();

        try
        {
            SetStatus(false, $"Connecting BLE ANCS to {devInfo.Name}...");
            GattDeviceService? svc = null;
            try
            {
                svc = await GattDeviceService.FromIdAsync(devInfo.Id, GattSharingMode.SharedReadAndWrite);
            }
            catch
            {
            }

            svc ??= await GattDeviceService.FromIdAsync(devInfo.Id);
            if (svc is null)
            {
                SetStatus(false, $"Could not open ANCS on {devInfo.Name}. Ensure Bluetooth is on and Phone Link is not holding exclusive lock.");
                return false;
            }

            return await AttachGattServiceCoreLockedAsync(svc, devInfo.Name, devInfo.Id).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CleanupGatt();
            SetStatus(false, $"ANCS attach failed on {devInfo.Name}: {ex.Message}");
            LogMessage?.Invoke($"[ANCS] Attach error: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> AttachGattServiceCoreLockedAsync(GattDeviceService svc, string displayName, string serviceId)
    {
        try
        {
            var access = await svc.RequestAccessAsync();
            if (access != DeviceAccessStatus.Allowed)
            {
                DisposeServiceTree(svc);
                SetStatus(false, $"Bluetooth ANCS access denied ({access}).");
                return false;
            }

            try
            {
                if (svc.Session.CanMaintainConnection)
                {
                    svc.Session.MaintainConnection = true;
                }
            }
            catch
            {
            }

            var charResult = await svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
            if (charResult.Status != GattCommunicationStatus.Success)
            {
                charResult = await svc.GetCharacteristicsAsync(BluetoothCacheMode.Cached);
            }

            if (charResult.Status != GattCommunicationStatus.Success)
            {
                DisposeServiceTree(svc);
                SetStatus(false, $"Paired to {displayName} (ANCS waiting for iPhone wake / BLE range: {charResult.Status}).");
                return false;
            }

            var notifChar = charResult.Characteristics.FirstOrDefault(c => c.Uuid == AncsGuids.NotificationSource);
            var dataChar = charResult.Characteristics.FirstOrDefault(c => c.Uuid == AncsGuids.DataSource);
            var controlChar = charResult.Characteristics.FirstOrDefault(c => c.Uuid == AncsGuids.ControlPoint);
            if (notifChar is null || dataChar is null || controlChar is null)
            {
                DisposeServiceTree(svc);
                SetStatus(false, $"ANCS characteristics incomplete on {displayName}.");
                return false;
            }

            // Subscribe Data Source BEFORE Notification Source per Apple ANCS specification.
            dataChar.ValueChanged += OnDataSourceChanged;
            var dataCccd = await dataChar.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
            if (dataCccd.Status != GattCommunicationStatus.Success)
            {
                dataChar.ValueChanged -= OnDataSourceChanged;
                DisposeServiceTree(svc);
                SetStatus(false, $"Data Source notify failed on {displayName}: {dataCccd.Status} (ensure 'Share System Notifications' is ON in iPhone Bluetooth settings).");
                return false;
            }

            notifChar.ValueChanged += OnNotificationSourceChanged;
            var notifCccd = await notifChar.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
            if (notifCccd.Status != GattCommunicationStatus.Success)
            {
                notifChar.ValueChanged -= OnNotificationSourceChanged;
                dataChar.ValueChanged -= OnDataSourceChanged;
                DisposeServiceTree(svc);
                SetStatus(false, $"Notification Source notify failed on {displayName}: {notifCccd.Status}");
                return false;
            }

            _service = svc;
            _bleDevice = svc.Device;
            if (_bleDevice is not null)
            {
                _bleDevice.ConnectionStatusChanged += OnBleConnectionStatusChanged;
            }
            _notifChar = notifChar;
            _dataChar = dataChar;
            _controlChar = controlChar;
            _connectedServiceId = serviceId;
            _consecutiveReconnectMisses = 0;
            Interlocked.Exchange(ref _autoRepairAttempted, 0);
            _assembler.Reset();

            SetStatus(true, $"Listening live BLE ANCS on {displayName}");
            LogMessage?.Invoke($"[ANCS] Connected and subscribed to {displayName} ({svc.SharingMode}).");
            return true;
        }
        catch (Exception ex)
        {
            DisposeServiceTree(svc);
            CleanupGatt();
            SetStatus(false, $"ANCS attach failed on {displayName}: {ex.Message}");
            LogMessage?.Invoke($"[ANCS] Attach error: {ex.Message}");
            return false;
        }
    }

    // GattDeviceService.Device is a separate COM handle; disposing only the service leaks it.
    private static void DisposeServiceTree(GattDeviceService svc)
    {
        BluetoothLEDevice? device = null;
        try { device = svc.Device; } catch { }
        try { svc.Dispose(); } catch { }
        try { device?.Dispose(); } catch { }
    }

    private void OnBleConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (_disposed || _autoConnectPaused)
        {
            return;
        }

        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
        {
            SetStatus(false, $"Waiting for {sender.Name} BLE link to resume...");
            SignalAutoReconnect();
        }
        else if (!_isConnected)
        {
            // Force a clean CCCD re-subscribe instead of assuming stale handles still push notifications.
            SetStatus(false, $"BLE link resumed on {sender.Name}; re-subscribing ANCS...");
            SignalAutoReconnect();
        }
        // A Connected event arriving after a live attach must not flag the working link as down;
        // forcing reconnect there relied on the reconnect loop to rebuild it, which itself
        // tears down a healthy ANCS session.
    }

    private async void OnNotificationSourceChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            byte[] data = ReadBuffer(args.CharacteristicValue);
            if (!AncsNotificationSourceEvent.TryParse(data, out var ev))
            {
                return;
            }

            _uidCategories[ev.NotificationUid] = ev.Category;
            _uidFlags[ev.NotificationUid] = ev.Flags;
            _uidEventIds[ev.NotificationUid] = ev.EventId;

            if (ev.EventId == AncsEventId.Removed)
            {
                // iOS reuses 32-bit UIDs; drop the cached per-UID state so it cannot grow forever.
                _uidCategories.TryRemove(ev.NotificationUid, out _);
                _uidFlags.TryRemove(ev.NotificationUid, out _);
                _uidEventIds.TryRemove(ev.NotificationUid, out _);
                NotificationDismissed?.Invoke(ev.NotificationUid);
                RunOnUi(() =>
                {
                    var match = Items.FirstOrDefault(x => x.NotificationUid == ev.NotificationUid && !x.IsRemoved);
                    if (match is not null)
                    {
                        match.IsRemoved = true;
                        match.StatusLabel = "Dismissed on iPhone";
                        RefreshCollectionItem(match);
                        SavePersistedHistory();
                    }
                });
                return;
            }

            var controlChar = _controlChar;
            if (_disposed || !_isConnected || controlChar is null)
            {
                return;
            }

            var attrs = AncsCodec.GetDefaultRequestedAttributeIds(ev.Flags);
            byte[] cmd = AncsCodec.BuildGetNotificationAttributes(ev.NotificationUid, ev.Flags);

            await _cpLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed || !_isConnected) return;
                _assembler.EnqueueNotificationRequest(ev.NotificationUid, attrs.Count);
                await controlChar.WriteValueWithResultAsync(cmd.AsBuffer(), GattWriteOption.WriteWithResponse);
            }
            finally
            {
                try { _cpLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
        catch (OperationCanceledException) when (_disposed || !_isConnected)
        {
        }
        catch (ObjectDisposedException) when (_disposed || !_isConnected)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed && _isConnected)
            {
                LogMessage?.Invoke($"[ANCS] Notification source error: {ex.Message}");
            }
        }
    }

    private async void OnDataSourceChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            if (_disposed || !_isConnected)
            {
                return;
            }
            byte[] chunk = ReadBuffer(args.CharacteristicValue);
            var completed = _assembler.PushChunk(chunk);
            foreach (object obj in completed)
            {
                if (obj is AncsNotificationAttributesResponse notif)
                {
                    await HandleCompletedNotificationAsync(notif).ConfigureAwait(false);
                }
                else if (obj is AncsAppAttributesResponse appResp && !string.IsNullOrWhiteSpace(appResp.DisplayName))
                {
                    _appDisplayNames[appResp.AppIdentifier] = appResp.DisplayName;
                    RunOnUi(() =>
                    {
                        bool updatedAny = false;
                        foreach (var item in Items.Where(i => string.Equals(i.AppIdentifier, appResp.AppIdentifier, StringComparison.OrdinalIgnoreCase)).ToList())
                        {
                            item.AppName = appResp.DisplayName;
                            RefreshCollectionItem(item);
                            updatedAny = true;
                        }
                        if (updatedAny)
                        {
                            SavePersistedHistory();
                        }
                    });
                }
            }
        }
        catch (OperationCanceledException) when (_disposed || !_isConnected)
        {
        }
        catch (ObjectDisposedException) when (_disposed || !_isConnected)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed && _isConnected)
            {
                LogMessage?.Invoke($"[ANCS] Data source parse error: {ex.Message}");
            }
        }
    }

    private async Task HandleCompletedNotificationAsync(AncsNotificationAttributesResponse notif)
    {
        string appName = _appDisplayNames.TryGetValue(notif.AppIdentifier, out var knownName)
            ? knownName
            : FallbackAppDisplayName(notif.AppIdentifier);

        var cat = _uidCategories.TryGetValue(notif.NotificationUid, out var c) ? c : AncsCategoryId.Other;
        AncsEventFlags flags = _uidFlags.TryGetValue(notif.NotificationUid, out var f) ? f : AncsEventFlags.None;
        AncsEventId eventId = _uidEventIds.TryGetValue(notif.NotificationUid, out var eId) ? eId : AncsEventId.Added;
        DateTimeOffset when = notif.ParsedDate ?? DateTimeOffset.Now;
        string title = string.IsNullOrWhiteSpace(notif.Title) ? appName : notif.Title;
        string subtitle = notif.Subtitle;
        string msg = string.IsNullOrWhiteSpace(notif.Message) ? "(No preview content)" : notif.Message;
        string? cachedIconPath = ToastIconCache.GetCachedIconPath(notif.AppIdentifier);

        var entry = new NotificationHistoryItem
        {
            Key = $"{notif.NotificationUid}_{when.ToUnixTimeSeconds()}",
            NotificationUid = notif.NotificationUid,
            AppIdentifier = notif.AppIdentifier,
            AppName = appName,
            CategoryLabel = AncsCodec.CategoryDisplayName(cat),
            Title = title,
            Subtitle = subtitle,
            Message = msg,
            StatusLabel = "Active on iPhone",
            TimeText = when.ToLocalTime().ToString("dd MMM HH:mm:ss"),
            ReceivedAtUtc = when.ToUniversalTime(),
            PositiveActionLabel = notif.PositiveActionLabel,
            NegativeActionLabel = notif.NegativeActionLabel,
            IsRemoved = false
        };

        RunOnUi(() =>
        {
            var existingIdx = -1;
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].NotificationUid == notif.NotificationUid && !Items[i].IsRemoved)
                {
                    existingIdx = i;
                    break;
                }
            }

            entry.EnsureAppIcon(RunOnUiApplyIcon);
            if (existingIdx >= 0)
            {
                Items[existingIdx] = entry;
            }
            else
            {
                Items.Insert(0, entry);
            }

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            _suppressDayRefresh = true;
            try
            {
                for (int i = Items.Count - 1; i >= 0; i--)
                {
                    if (!AncsRetentionPolicy.IsWithinRetention(Items[i].ReceivedAtUtc, nowUtc) || i >= MaxHistorySafetyCap)
                    {
                        Items.RemoveAt(i);
                    }
                }
            }
            finally
            {
                _suppressDayRefresh = false;
            }

            RebuildDayItems();
            SavePersistedHistory();
            StatusChanged?.Invoke();

            if (AncsForwardingPolicy.ShouldForwardToWindowsToast(eventId, flags, alreadyActiveInHistory: existingIdx >= 0))
            {
                NewRealtimeNotificationReceived?.Invoke(entry, cachedIconPath, (flags & AncsEventFlags.Silent) != 0);
            }
        });

        // Resolve friendly app DisplayName via ANCS GetAppAttributes if not cached yet.
        var ctrl = _controlChar;
        if (!_disposed && _isConnected &&
            !string.IsNullOrWhiteSpace(notif.AppIdentifier) &&
            !_appDisplayNames.ContainsKey(notif.AppIdentifier) &&
            ctrl is not null)
        {
            try
            {
                byte[] appCmd = AncsCodec.BuildGetAppAttributes(notif.AppIdentifier);
                await _cpLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_disposed || !_isConnected) return;
                    _assembler.EnqueueAppAttributeRequest();
                    await ctrl.WriteValueWithResultAsync(appCmd.AsBuffer(), GattWriteOption.WriteWithResponse);
                }
                finally
                {
                    try { _cpLock.Release(); } catch (ObjectDisposedException) { }
                }
            }
            catch
            {
            }
        }
    }

    private void RebuildDayItems()
    {
        RefreshDayFilter();
        StatusChanged?.Invoke();
    }

    private void RefreshCollectionItem(NotificationHistoryItem item)
    {
        // Re-insert only this row (same index) so the ListView re-renders it without clearing
        // and rebuilding the whole day list for every icon/name/status update.
        int dayIdx = DayItems.IndexOf(item);
        if (dayIdx >= 0)
        {
            DayItems.RemoveAt(dayIdx);
            DayItems.Insert(dayIdx, item);
        }
    }

    // Loads cached artwork for every persisted row and starts lookups for the rest.
    // Called after history load and after each new notification is stored.
    public void EnsureIconsForAll()
    {
        RunOnUi(() =>
        {
            foreach (var item in Items.ToList())
            {
                item.EnsureAppIcon(RunOnUiApplyIcon);
            }
        });
    }

    private void RunOnUiApplyIcon(NotificationHistoryItem item, string path)
    {
        RunOnUi(() =>
        {
            item.ApplyIcon(path);
            RefreshCollectionItem(item);
            SavePersistedHistory();
        });
    }

    private static string FallbackAppDisplayName(string bundleId)
    {
        if (string.IsNullOrWhiteSpace(bundleId))
        {
            return "iPhone";
        }
        string leaf = bundleId.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? bundleId;
        return leaf.Length > 0 ? char.ToUpperInvariant(leaf[0]) + leaf[1..] : bundleId;
    }

    private static byte[] ReadBuffer(IBuffer buf)
    {
        using var reader = DataReader.FromBuffer(buf);
        byte[] bytes = new byte[reader.UnconsumedBufferLength];
        reader.ReadBytes(bytes);
        return bytes;
    }

    internal static List<NotificationHistoryItem> PruneExpiredItems(
        IEnumerable<NotificationHistoryItem> source,
        DateTimeOffset nowUtc)
    {
        return source
            .Where(i => AncsRetentionPolicy.IsWithinRetention(i.ReceivedAtUtc, nowUtc))
            .OrderByDescending(i => i.ReceivedAtUtc)
            .Take(MaxHistorySafetyCap)
            .ToList();
    }

    private void LoadPersistedHistory()
    {
        lock (_historyFileSync)
        {
            try
            {
                if (!File.Exists(_historyFilePath))
                {
                    return;
                }

                var loaded = JsonSerializer.Deserialize<List<NotificationHistoryItem>>(
                    File.ReadAllText(_historyFilePath, Encoding.UTF8));
                if (loaded is null)
                {
                    return;
                }

                var pruned = PruneExpiredItems(loaded, DateTimeOffset.UtcNow);
                foreach (var item in pruned)
                {
                    Items.Add(item);
                }

                if (pruned.Count < loaded.Count)
                {
                    WriteHistorySnapshotLocked(pruned);
                }
            }
            catch
            {
            }
        }
    }

    private void SavePersistedHistory()
    {
        var snapshot = PruneExpiredItems(Items.ToList(), DateTimeOffset.UtcNow);
        bool startWorker;
        lock (_historySaveSync)
        {
            _latestHistorySnapshot = snapshot;
            startWorker = !_historySaveScheduled;
            _historySaveScheduled = true;
        }
        if (startWorker)
        {
            _ = Task.Run(HistoryPersistLoopAsync);
        }
    }

    // Bumped by ClearHistory so an in-flight persist loop cannot resurrect a deleted snapshot.
    private long _historyGeneration;

    private async Task HistoryPersistLoopAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(150).ConfigureAwait(false);
                List<NotificationHistoryItem>? snapshot;
                long generation;
                lock (_historySaveSync)
                {
                    snapshot = _latestHistorySnapshot;
                    generation = Volatile.Read(ref _historyGeneration);
                    _latestHistorySnapshot = null;
                    if (snapshot is null)
                    {
                        _historySaveScheduled = false;
                        return;
                    }
                }
                lock (_historyFileSync)
                {
                    // Skip if the history was cleared while this snapshot was queued.
                    if (generation == Volatile.Read(ref _historyGeneration))
                    {
                        WriteHistorySnapshotLocked(snapshot);
                    }
                }
            }
        }
        catch
        {
            lock (_historySaveSync)
            {
                _historySaveScheduled = false;
            }
        }
    }

    private void WriteHistorySnapshotLocked(List<NotificationHistoryItem> snapshot)
    {
        try
        {
            string tmp = _historyFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions), Encoding.UTF8);
            File.Move(tmp, _historyFilePath, overwrite: true);
        }
        catch
        {
        }
    }

    private void DeletePersistedHistoryFiles()
    {
        lock (_historyFileSync)
        {
            try
            {
                if (File.Exists(_historyFilePath)) File.Delete(_historyFilePath);
                string tmp = _historyFilePath + ".tmp";
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch
            {
            }
        }
    }

    private void SetStatus(bool connected, string text)
    {
        _isConnected = connected;
        _statusText = text;
        RunOnUi(() => StatusChanged?.Invoke());
    }

    private void RunOnUi(Action action)
    {
        if (_disposed)
        {
            return;
        }
        if (_uiDispatcher.HasThreadAccess)
        {
            action();
            return;
        }
        _uiDispatcher.TryEnqueue(() => action());
    }

    private Task RunOnUiAsync(Action action)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }
        if (_uiDispatcher.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_uiDispatcher.TryEnqueue(() =>
        {
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetResult();
        }
        return tcs.Task;
    }

    private void CleanupGatt()
    {
        if (_service is not null)
        {
            try
            {
                if (_service.Session.CanMaintainConnection)
                {
                    _service.Session.MaintainConnection = false;
                }
            }
            catch
            {
            }
        }
        if (_notifChar is not null)
        {
            _notifChar.ValueChanged -= OnNotificationSourceChanged;
            _notifChar = null;
        }
        if (_dataChar is not null)
        {
            _dataChar.ValueChanged -= OnDataSourceChanged;
            _dataChar = null;
        }
        if (_bleDevice is not null)
        {
            _bleDevice.ConnectionStatusChanged -= OnBleConnectionStatusChanged;
            _bleDevice.Dispose();
            _bleDevice = null;
        }
        _controlChar = null;
        if (_service is not null)
        {
            try { _service.Dispose(); } catch { }
            _service = null;
        }
        _connectedServiceId = null;
        _isConnected = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _serviceCts?.Cancel(); } catch { }
        SignalAutoReconnect();
        if (_watcher is not null)
        {
            try { _watcher.Stop(); } catch { }
            _watcher = null;
        }
        if (_bleDeviceWatcher is not null)
        {
            try { _bleDeviceWatcher.Stop(); } catch { }
            _bleDeviceWatcher = null;
        }
        foreach (var kv in _watchedBleDevices.ToArray())
        {
            if (_watchedBleDevices.TryRemove(kv.Key, out var ble))
            {
                try { ble.ConnectionStatusChanged -= OnWatchedBleConnectionStatusChanged; } catch { }
                try { ble.Dispose(); } catch { }
            }
        }
        if (_autoReconnectTask is not null)
        {
            try { await _autoReconnectTask.WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false); } catch { }
            _autoReconnectTask = null;
        }
        _serviceCts?.Dispose();
        _serviceCts = null;
        try { await DisconnectAsync().WaitAsync(TimeSpan.FromMilliseconds(800)).ConfigureAwait(false); } catch { }
        try { _reconnectSignal.Dispose(); } catch { }
        // Semaphores are intentionally not disposed: watcher/GATT handlers may still be waiting
        // on them during shutdown; disposing would throw ObjectDisposedException in background tasks.

        List<NotificationHistoryItem>? pendingSnapshot;
        lock (_historySaveSync)
        {
            pendingSnapshot = _latestHistorySnapshot;
            _latestHistorySnapshot = null;
            _historySaveScheduled = false;
        }
        if (pendingSnapshot is not null)
        {
            lock (_historyFileSync)
            {
                WriteHistorySnapshotLocked(pendingSnapshot);
            }
        }
    }
}
