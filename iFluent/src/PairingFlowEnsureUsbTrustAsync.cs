namespace iFluent;

// Waits until the iPhone trusts this PC over USB: reuses an existing pair record or triggers the
// on-device "Trust" prompt (Pair) and saves the record once the user confirms.
public sealed partial class PairingFlow
{
    // Proses ini memastikan trust USB sudah ada sebelum reset/setup dimulai.
    // Jika pairing record sudah tersimpan, langsung true; jika belum, Pair dijalankan sehingga iPhone
    // menampilkan dialog Trust dan fungsi ini menunggu sampai user menekan Trust/Pair.
    public async Task<bool> EnsureUsbTrustAsync(uint usbDeviceId, string udid, CancellationToken ct)
    {
        Trace.Step("src/PairingFlowEnsureUsbTrustAsync.cs:10", "enter method");
        try
        {
            await AcquirePairingRecordAsync(usbDeviceId, udid, ct).ConfigureAwait(false);
            Trace.Step("src/PairingFlowEnsureUsbTrustAsync.cs:14", "USB trust record ready");
            return true;
        }
        catch (OperationCanceledException)
        {
            Trace.Step("src/PairingFlowEnsureUsbTrustAsync.cs:18", "trust wait cancelled");
            return false;
        }
        catch (Exception ex)
        {
            Trace.Step("src/PairingFlowEnsureUsbTrustAsync.cs:22", $"trust wait failed: {ex.Message}");
            return false;
        }
    }
}
