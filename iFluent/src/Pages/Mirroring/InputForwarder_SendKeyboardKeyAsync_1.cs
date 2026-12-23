using iFluent.Services;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Media;

namespace iFluent.Pages.Mirroring;

// Touch and keyboard input forwarding: maps UI gestures to HID reports on a single ordered command queue.
// Moves are coalescible (dropped when the queue is full); down/up always wait for room so taps never stick.
public partial class InputForwarder
{
    // Proses ini meneruskan tombol keyboard PC ke iPhone sebagai laporan HID.
    // Jika Ctrl+C/V/X ditekan, Ctrl dipetakan ke Command iOS; khusus Ctrl+V, clipboard PC di-push dulu
    // ke iPhone lalu keystroke paste sintetis dikirim setelah upload selesai.
    public Task SendKeyboardKeyAsync(int virtualKey, bool down, bool ctrlPressed, bool shiftPressed, bool altPressed, bool cmdPressed)
    {
        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:15", "enter method");
        if (_hid() is null)
        {
            Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:17", "enter if");
            return Task.CompletedTask;
        }

        bool isCtrlVk = virtualKey is 0x11 or 0xA2 or 0xA3;
        byte usage;
        if (isCtrlVk)
        {
            Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:24", "enter if");
            Volatile.Write(ref _isCtrlHeldOnPc, down);
            usage = HidController.KeyLeftGui;
        }
        else if (!HidController.TryMapVirtualKeyToHidUsage(virtualKey, out usage))
        {
            Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:29", "enter else if");
            return Task.CompletedTask;
        }

        bool effectiveCmd = cmdPressed || ctrlPressed;
        if (effectiveCmd && down && virtualKey == 0x56 && _clipboard() is not null)
        {
            Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:35", "enter if");
            long pasteGen = Interlocked.Increment(ref _syntheticPasteGeneration);
            _syntheticPastes.NoteSyntheticPaste();
            _ = Task.Run(async () =>
            {
                using var pasteTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken());
                pasteTimeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:43", "enter try");
                    Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:44", "before await");
                    await _clipboard()!.PushCurrentPcClipboardAsync(pasteTimeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!_lifetimeToken().IsCancellationRequested)
                {
                    Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:47", "enter catch");
                    _log("[Clipboard] Auto-paste skipped: upload still in progress after 5s. Press Ctrl+V once upload finishes.");
                    return;
                }
                catch (Exception ex)
                {
                    Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:52", "enter catch");
                    _log($"[Clipboard] Paste sync skipped: {ex.Message}");
                }
                if (pasteGen != Volatile.Read(ref _syntheticPasteGeneration))
                {
                    Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:56", "enter if");
                    return;
                }
                try
                {
                    Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:60", "enter try");
                    await Enqueue(async () =>
                    {
                        if (_hid() is not { } hid || pasteGen != Volatile.Read(ref _syntheticPasteGeneration)) return;
                        bool ownGuiDown = !Volatile.Read(ref _isCtrlHeldOnPc);
                        var ct = _lifetimeToken();
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:66", "check if");
                        if (shiftPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftShift, HidButtonState.Down, ct).ConfigureAwait(false);
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:67", "check if");
                        if (ownGuiDown) await hid.SendKeyboardKeyAsync(HidController.KeyLeftGui, HidButtonState.Down, ct).ConfigureAwait(false);
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:68", "check if");
                        if (altPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftAlt, HidButtonState.Down, ct).ConfigureAwait(false);
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:69", "before await");
                        await hid.SendKeyboardKeyAsync(usage, HidButtonState.Down, ct).ConfigureAwait(false);
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:70", "before await");
                        await hid.SendKeyboardKeyAsync(usage, HidButtonState.Up, ct).ConfigureAwait(false);
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:71", "check if");
                        if (altPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftAlt, HidButtonState.Up, ct).ConfigureAwait(false);
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:72", "check if");
                        if (ownGuiDown) await hid.SendKeyboardKeyAsync(HidController.KeyLeftGui, HidButtonState.Up, ct).ConfigureAwait(false);
                        Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:73", "check if");
                        if (shiftPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftShift, HidButtonState.Up, ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:77", "enter catch");
                    _log($"[Clipboard] Paste keystroke skipped: {ex.Message}");
                }
            });
            return Task.CompletedTask;
        }
        if (!down && virtualKey == 0x56 && _syntheticPastes.TryConsumePhysicalKeyUp())
        {
            Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:84", "enter if");
            return Task.CompletedTask;
        }

        return Enqueue(async () =>
        {
            if (_hid() is not { } hid)
            {
                return;
            }

            HidButtonState st = down ? HidButtonState.Down : HidButtonState.Up;
            bool isModKey = virtualKey is 0x10 or 0xA0 or 0xA1 or 0x11 or 0xA2 or 0xA3 or 0x12 or 0xA4 or 0xA5 or 0x5B or 0x5C;
            var ct = _lifetimeToken();
            if (!isModKey && down)
            {
                Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:99", "enter if");
                Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:100", "check if");
                if (shiftPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftShift, HidButtonState.Down, ct).ConfigureAwait(false);
                Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:101", "check if");
                if (effectiveCmd) await hid.SendKeyboardKeyAsync(HidController.KeyLeftGui, HidButtonState.Down, ct).ConfigureAwait(false);
                Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:102", "check if");
                if (altPressed) await hid.SendKeyboardKeyAsync(HidController.KeyLeftAlt, HidButtonState.Down, ct).ConfigureAwait(false);
            }

            Trace.Step("src/Pages/Mirroring/InputForwarder_SendKeyboardKeyAsync_1.cs:105", "before await");
            await hid.SendKeyboardKeyAsync(usage, st, ct).ConfigureAwait(false);
        });
    }
}
