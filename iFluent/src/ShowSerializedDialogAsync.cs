using System.Diagnostics;
using System.Runtime.InteropServices;
using iFluent.Pages.Mirroring;
using iFluent.Pages.Onboarding;
using iFluent.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace iFluent;

// Application shell: navigation between Mirroring / Notifications / Settings pages, window sizing to the
// video aspect, the window-scoped alert modal + InfoBar, tray icon integration, dialog serialization and
// onboarding prompt wiring. Page-specific behavior lives in each page's folder.
public partial class MainWindow
{
    private async Task<T> ShowSerializedDialogAsync<T>(Func<Task<T>> dialogFactory, CancellationToken ct = default)
    {
        Trace.Step("src/ShowSerializedDialogAsync.cs:23", "enter method");
        Trace.Step("src/ShowSerializedDialogAsync.cs:24", "before await");
        await _dialogGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Trace.Step("src/ShowSerializedDialogAsync.cs:26", "enter try");
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    Trace.Step("src/ShowSerializedDialogAsync.cs:31", "enter try");
                    if (_closingStarted || Content?.XamlRoot is null)
                    {
                        Trace.Step("src/ShowSerializedDialogAsync.cs:33", "enter if");
                        tcs.TrySetCanceled();
                        return;
                    }
                    if (CenterAlertModal.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(CenterAlertModal.Message))
                    {
                        Trace.Step("src/ShowSerializedDialogAsync.cs:38", "enter if");
                        _alertQueue.Enqueue((CenterAlertModal.Message, _currentAlertKind));
                    }
                    _currentAlertIsConnectionNotice = false;
                    _pendingBannerActionUrl = null;
                    CenterAlertModal.Visibility = Visibility.Collapsed;
                    T result = await dialogFactory();
                    tcs.TrySetResult(result);
                }
                catch (OperationCanceledException)
                {
                    Trace.Step("src/ShowSerializedDialogAsync.cs:48", "enter catch");
                    tcs.TrySetCanceled();
                }
                catch (Exception ex)
                {
                    Trace.Step("src/ShowSerializedDialogAsync.cs:52", "enter catch");
                    tcs.TrySetException(ex);
                }
                finally
                {
                    Trace.Step("src/ShowSerializedDialogAsync.cs:56", "enter finally");
                    if (!_closingStarted && CenterAlertModal.Visibility != Visibility.Visible)
                    {
                        Trace.Step("src/ShowSerializedDialogAsync.cs:58", "enter if");
                        DismissOrAdvanceCenterAlert();
                    }
                }
            }))
            {
                tcs.TrySetCanceled();
            }
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            Trace.Step("src/ShowSerializedDialogAsync.cs:69", "enter finally");
            _dialogGate.Release();
        }
    }
}
