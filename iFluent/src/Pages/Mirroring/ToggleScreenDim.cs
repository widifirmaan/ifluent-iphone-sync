namespace iFluent.Pages.Mirroring;

// Toggles iPhone screen dimming via HID.
public sealed partial class MirroringController
{
    // Proses ini membalik status dim layar iPhone lewat HID (DimScreen/UndimScreen).
    // Jika HID belum tersambung atau perintah gagal, status tidak berubah dan error dicatat.
    public async Task ToggleScreenDimAsync()
    {
        Trace.Step("src/Pages/Mirroring/ToggleScreenDim.cs:9", "enter method");
        if (Volatile.Read(ref _hid) is not { } hid)
        {
            return;
        }
        try
        {
            Trace.Step("src/Pages/Mirroring/ToggleScreenDim.cs:15", "enter try");
            if (hid.IsScreenDimmed)
            {
                Trace.Step("src/Pages/Mirroring/ToggleScreenDim.cs:17", "enter if");
                if (await hid.UndimScreenAsync(ct: _lifetimeCts.Token).ConfigureAwait(false))
                {
                    Trace.Step("src/Pages/Mirroring/ToggleScreenDim.cs:19", "enter if");
                    _app.Log("[HID] Restored iPhone screen brightness (undimmed).");
                }
            }
            else
            {
                Trace.Step("src/Pages/Mirroring/ToggleScreenDim.cs:24", "enter else");
                if (await hid.DimScreenAsync(ct: _lifetimeCts.Token).ConfigureAwait(false))
                {
                    Trace.Step("src/Pages/Mirroring/ToggleScreenDim.cs:26", "enter if");
                    _app.Log("[HID] Dimmed iPhone screen.");
                }
            }
        }
        catch (Exception ex)
        {
            Trace.Step("src/Pages/Mirroring/ToggleScreenDim.cs:32", "enter catch");
            _app.Log($"[HID] Screen dim toggle failed: {ex.Message}");
        }
        RaiseStateChanged();
    }
}
