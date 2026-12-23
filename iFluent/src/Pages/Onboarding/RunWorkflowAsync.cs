using iFluent.Services;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Usbmux;

namespace iFluent.Pages.Onboarding;

// USB onboarding: the modal workflow shown when an iPhone is plugged in via USB.
// Reset confirmation -> USB pairing flow (Trust, Wi-Fi sync, Developer Mode, RemotePairing, DDI, tunnel, Bluetooth) ->
// PIN prompt -> optional Tailscale prompt -> "unplug USB" -> automatic Wi-Fi connect after unplug.
public partial class OnboardingController
{
    // Proses ini menjalankan seluruh onboarding USB:
    // 1. putus sesi wireless lama, 2. konfirmasi reset, 3. reset state aplikasi,
    // 4. loop PairingFlow (Trust -> Wi-Fi sync -> Developer Mode -> RemotePairing -> DDI -> tunnel -> Bluetooth)
    //    dengan modal Retry saat langkah butuh aksi user, 5. prompt PIN, 6. prompt Tailscale (opsional),
    // 7. tunggu kabel USB dicabut.
    private async Task RunWorkflowAsync(uint initialUsbDeviceId, string udid, CancellationTokenSource flowCts)
    {
        Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:18", "enter method");
        CancellationToken flowToken = flowCts.Token;

        try
        {
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:23", "enter try");
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:24", "before await");
            await _app.Mirror.TeardownForOnboardingAsync(flowToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:27", "enter catch");
            CleanupFlow(flowCts);
            return;
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:33", "enter catch");
            _app.Log($"[USB Setup] Teardown before setup failed: {ex.Message}");
            CleanupFlow(flowCts);
            return;
        }

        try
        {
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:41", "enter try");
            _app.Mirror.SetExternalStatus(ConnectionPhase.UsbDetected, "USB iPhone detected. Waiting for Trust on iPhone...", 5);

            // Start waiting for the iPhone Trust prompt in parallel; the dialog's Yes button stays
            // disabled until the user taps Trust on the iPhone.
            var trustFlow = new PairingFlow(_app.Vault);
            Task<bool> trustTask = trustFlow.EnsureUsbTrustAsync(initialUsbDeviceId, udid, flowToken);
            bool confirmed = _prompts is null || await _prompts.ConfirmResetAsync(udid, trustTask, flowToken).ConfigureAwait(false);
            if (!confirmed)
            {
                Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:46", "enter if");
                lock (_sync)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:48", "enter lock");
                    if (string.Equals(_activeUsbUdid, udid, StringComparison.OrdinalIgnoreCase))
                    {
                        Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:50", "enter if");
                        _usbDeclinedOnCurrentPlug = true;
                    }
                }
                _app.Mirror.SetExternalStatus(ConnectionPhase.Idle, string.Empty, 0);
                _app.Log($"[USB] User declined reset & setup for {AppController.ShortUdid(udid)}.");
                try { flowCts.Cancel(); } catch { }
                return;
            }

            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:60", "before await");
            await OnboardingReset.ResetAllAsync(_app, flowToken).ConfigureAwait(false);

            string deviceName = "iPhone";
            string? bluetoothMac = null;

            // Step 2: Auto-Unlock PIN entry.
            _app.Mirror.SetExternalStatus(ConnectionPhase.WaitingForPinSetup, "Enter iPhone passcode for Wi-Fi auto-unlock...", 92);
            (string? pin, bool noPin) = _prompts is not null
                ? await _prompts.PromptPinAsync(udid, deviceName, flowToken).ConfigureAwait(false)
                : (null, true);
            _app.Vault.SaveDevicePin(udid, pin, noPin);
            _app.RefreshSavedDevices();

            // Step 3: Optional Tailscale toggle (only when Windows is logged in to Tailscale).
            TailscaleStatusSnapshot tsSnap = await _app.RefreshTailscaleAsync().ConfigureAwait(false);
            if (tsSnap.IsLoggedIn && !flowToken.IsCancellationRequested && _prompts is not null)
            {
                Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:163", "enter if");
                _app.Mirror.SetExternalStatus(ConnectionPhase.ProvisioningWifiAndDdi, "Configure Tailscale access...", 94);
                TailscaleSetupResult tsChoice = await _prompts.PromptTailscaleAsync(tsSnap, flowToken).ConfigureAwait(false);
                if (tsChoice.Saved)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:167", "enter if");
                    _app.UpdateTailscaleSettings(tsChoice.Enabled, tsChoice.PreferOverLan, tsChoice.SelectedIp);
                }
            }



            // Loop USB provisioning until it succeeds, user cancels, or USB is unplugged.
            while (!flowToken.IsCancellationRequested)
            {
                Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:67", "enter while");
                uint? currentUsbId = await ResolveActiveUsbDeviceIdAsync(udid, initialUsbDeviceId, flowToken).ConfigureAwait(false);
                if (currentUsbId is null)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:70", "enter if");
                    flowToken.ThrowIfCancellationRequested();
                    _app.Mirror.SetExternalStatus(ConnectionPhase.Error,
                        "USB disconnected during pairing setup. Plug your iPhone back into USB to restart from the beginning.", 0);
                    return;
                }

                ActionRequiredException? stepFailure = null;
                Exception? unexpectedFailure = null;

                var progress = new InlineProgress<PairingProgress>(p => _app.Mirror.SetExternalStatus(
                    p.Step == PairingStep.PairingRecord ? ConnectionPhase.WaitingForTrust : ConnectionPhase.ProvisioningWifiAndDdi,
                    p.Message, p.Percent));
                var flow = new PairingFlow(_app.Vault, progress: progress);
                try
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:83", "enter try");
                    var paired = await flow.RunUsbPairingAsync(
                        currentUsbId.Value,
                        udid,
                        async (btMac, name, ct) =>
                        {
                            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:89", "before await");
                            // Auto-forget any old Windows Bluetooth pairing for this iPhone first, so iOS shows a fresh Pair request.
                            _app.Log($"[USB Setup] Forgetting old Bluetooth pairing for '{name ?? btMac}' before pairing...");
                            await _app.Notifications.ResetAndUnpairTargetsAsync(
                                new[] { (btMac, name) }, clearHistory: false, statusMessage: null, ct: ct).ConfigureAwait(false);
                            await _app.Bluetooth.UnpairEndpointsAsync(new[] { (btMac, name) }, ct).ConfigureAwait(false);
                            try { await Task.Delay(350, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
                            _app.Notifications.SetTargetDeviceHint(btMac, name, signalReconnect: false);
                            bool btReady = await _app.Bluetooth.EnsurePairedAsync(btMac, name, ct, connectAfterPair: false).ConfigureAwait(false);
                            if (btReady)
                            {
                                // Allow ANCS notifications immediately after Bluetooth pairing, while still on USB.
                                _app.Notifications.SetTargetDeviceHint(btMac, name, signalReconnect: true);
                                _app.Log("[USB Setup] Bluetooth paired. ANCS notifications enabled.");
                            }
                            return btReady;
                        },
                        forceFreshRemotePairing: true,
                        flowToken).ConfigureAwait(false);

                    deviceName = paired.Name;
                    bluetoothMac = paired.BluetoothMac;
                    try { await paired.Tunnel.DisposeAsync().ConfigureAwait(false); } catch { }
                    string? wifiIp = await Pages.Mirroring.WifiIpDetector.TryDetectAsync(_app.Vault, udid, flowToken).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(wifiIp))
                    {
                        Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:102", "enter if");
                        _app.Vault.UpdateLastWifiEndpoint(udid, wifiIp, 0);
                    }
                    break;
                }
                catch (ActionRequiredException stepEx)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:108", "enter catch");
                    stepFailure = stepEx;
                }
                catch (OperationCanceledException)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:112", "enter catch");
                    throw;
                }
                catch (Exception ex)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:116", "enter catch");
                    unexpectedFailure = ex;
                }

                if (flowToken.IsCancellationRequested ||
                    await ResolveActiveUsbDeviceIdAsync(udid, null, flowToken).ConfigureAwait(false) is null)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:122", "enter if");
                    flowToken.ThrowIfCancellationRequested();
                    return;
                }

                if (stepFailure is not null)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:128", "enter if");
                    _app.Log($"[USB Setup Action] {stepFailure.Title}: {stepFailure.UserMessage}");
                    _app.Mirror.SetExternalStatus(ConnectionPhase.Error, stepFailure.UserMessage, 0);
                    bool retry = await PromptRetrySafeAsync(stepFailure.Title, stepFailure.UserMessage, flowToken).ConfigureAwait(false);
                    if (!retry)
                    {
                        Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:133", "enter if");
                        AbortToIdle();
                        return;
                    }
                }
                else if (unexpectedFailure is not null)
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:139", "enter else if");
                    string msg = $"USB setup hit an unexpected error: {unexpectedFailure.Message}. Unlock your iPhone on USB and click Retry.";
                    _app.Log($"[USB Error] {unexpectedFailure}");
                    _app.Mirror.SetExternalStatus(ConnectionPhase.Error, msg, 0);
                    bool retry = await PromptRetrySafeAsync("USB Setup Error", msg, flowToken).ConfigureAwait(false);
                    if (!retry)
                    {
                        Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:145", "enter if");
                        AbortToIdle();
                        return;
                    }
                }
            }

            _app.Notifications.SetTargetDeviceHint(bluetoothMac, deviceName, signalReconnect: true);
            _app.RefreshSavedDevices();

            // Step 4: verify USB is still attached before switching to WaitingForUsbUnplug.
            bool stillPlugged = !flowToken.IsCancellationRequested &&
                await ResolveActiveUsbDeviceIdAsync(udid, null, flowToken).ConfigureAwait(false) is not null;
            if (!stillPlugged)
            {
                Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:179", "enter if");
                flowToken.ThrowIfCancellationRequested();
                return;
            }

            lock (_sync)
            {
                Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:185", "enter lock");
                if (_activeUsbDeviceId is null || !string.Equals(_activeUsbUdid, udid, StringComparison.OrdinalIgnoreCase))
                {
                    Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:187", "enter if");
                    return;
                }
                _usbReadyForUnplugWifi = true;
            }
            _app.Mirror.SetExternalStatus(
                ConnectionPhase.WaitingForUsbUnplug,
                $"Wi-Fi, PIN, & Bluetooth ready for {deviceName}. Unplug the USB cable now to activate Mirror, Audio, Notifications, and Clipboard.",
                100);
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:198", "enter catch");
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:202", "enter catch");
            _app.Log($"[USB Setup] Failed: {ex.Message}");
        }
        finally
        {
            Trace.Step("src/Pages/Onboarding/RunWorkflowAsync.cs:207", "enter finally");
            CleanupFlow(flowCts);
        }
    }
}
