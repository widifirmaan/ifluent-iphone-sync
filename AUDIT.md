# AUDIT iFluent terhadap SPEC.md.txt

Repo: `C:\Users\widif\Projects\iphone-fluent-winui`
Sumber kebenaran: `SPEC.md.txt` (T1–T15).
Sifat audit: baca saja. Tidak ada file source yang diubah.

## 1. Daftar file source yang dibaca sampai habis

Semua file source di repo (73 file `.cs`, `.xaml`, `.csproj`, `.manifest`, di luar `obj/` dan `bin/`) dibaca sampai baris terakhir:

**IphoneFluent.App.Core**
- src/IphoneFluent.App.Core/AppPreferences.cs
- src/IphoneFluent.App.Core/SessionLogWriter.cs
- src/IphoneFluent.App.Core/SingleInstanceGuard.cs
- src/IphoneFluent.App.Core/SyntheticPasteTracker.cs
- src/IphoneFluent.App.Core/TailscaleService.cs
- src/IphoneFluent.App.Core/IphoneFluent.App.Core.csproj

**IphoneFluent.App**
- src/IphoneFluent.App/App.xaml
- src/IphoneFluent.App/App.xaml.cs
- src/IphoneFluent.App/MainWindow.xaml
- src/IphoneFluent.App/MainWindow.xaml.cs
- src/IphoneFluent.App/IphoneFluent.App.csproj
- src/IphoneFluent.App/app.manifest
- src/IphoneFluent.App/Controls/CenterModal.xaml
- src/IphoneFluent.App/Controls/CenterModal.xaml.cs
- src/IphoneFluent.App/Dialogs/PinPromptDialog.cs
- src/IphoneFluent.App/Dialogs/UsbOnboardingDialogs.cs
- src/IphoneFluent.App/Services/AncsNotificationService.cs
- src/IphoneFluent.App/Services/AppIconService.cs
- src/IphoneFluent.App/Services/EnvironmentDiagnostics.cs
- src/IphoneFluent.App/Services/IphoneControllerService.cs
- src/IphoneFluent.App/Services/WindowsNotificationForwarder.cs

**IphoneFluent.AppleProtocol**
- src/IphoneFluent.AppleProtocol/ConnectionOrchestrator.cs
- src/IphoneFluent.AppleProtocol/EnvironmentDiagnostics.cs
- src/IphoneFluent.AppleProtocol/IphoneFluent.AppleProtocol.csproj
- src/IphoneFluent.AppleProtocol/Ddi/CryptexdClient.cs
- src/IphoneFluent.AppleProtocol/Ddi/DdiManager.cs
- src/IphoneFluent.AppleProtocol/Ddi/MobileImageMounterClient.cs
- src/IphoneFluent.AppleProtocol/Ddi/TssClient.cs
- src/IphoneFluent.AppleProtocol/Discovery/MdnsDiscovery.cs
- src/IphoneFluent.AppleProtocol/Lockdown/AmfiClient.cs
- src/IphoneFluent.AppleProtocol/Lockdown/CertificateGenerator.cs
- src/IphoneFluent.AppleProtocol/Lockdown/LockdownClient.cs
- src/IphoneFluent.AppleProtocol/Lockdown/PairingRecord.cs
- src/IphoneFluent.AppleProtocol/Plist/PlistCodec.cs
- src/IphoneFluent.AppleProtocol/Plist/PlistValue.cs
- src/IphoneFluent.AppleProtocol/RemotePairing/RemotePairingClient.cs
- src/IphoneFluent.AppleProtocol/RemoteXpc/CoreDeviceServiceClient.cs
- src/IphoneFluent.AppleProtocol/RemoteXpc/Http2Framing.cs
- src/IphoneFluent.AppleProtocol/RemoteXpc/RemoteXpcClient.cs
- src/IphoneFluent.AppleProtocol/RemoteXpc/RsdHandshake.cs
- src/IphoneFluent.AppleProtocol/RemoteXpc/XpcMessage.cs
- src/IphoneFluent.AppleProtocol/RemoteXpc/XpcObject.cs
- src/IphoneFluent.AppleProtocol/Security/AppleCrypto.cs
- src/IphoneFluent.AppleProtocol/Security/DeviceSecretVault.cs
- src/IphoneFluent.AppleProtocol/Security/OpackCodec.cs
- src/IphoneFluent.AppleProtocol/Security/SipHash24.cs
- src/IphoneFluent.AppleProtocol/Security/Srp6a.cs
- src/IphoneFluent.AppleProtocol/Security/Tlv8Codec.cs
- src/IphoneFluent.AppleProtocol/Services/Ancs/AncsCodec.cs
- src/IphoneFluent.AppleProtocol/Services/DisplayServiceClient.cs
- src/IphoneFluent.AppleProtocol/Services/DisplayStream/HevcH264Depacketizer.cs
- src/IphoneFluent.AppleProtocol/Services/DisplayStream/MediaNegotiation.cs
- src/IphoneFluent.AppleProtocol/Services/DisplayStream/RtpRtcpCodec.cs
- src/IphoneFluent.AppleProtocol/Services/HidController.cs
- src/IphoneFluent.AppleProtocol/Services/OrientationServiceClient.cs
- src/IphoneFluent.AppleProtocol/Services/PasteboardServiceClient.cs
- src/IphoneFluent.AppleProtocol/Tunnel/CdTunnel.cs
- src/IphoneFluent.AppleProtocol/Tunnel/TlsPskStream.cs
- src/IphoneFluent.AppleProtocol/Tunnel/TunnelPackets.cs
- src/IphoneFluent.AppleProtocol/Tunnel/UserspaceIpv6TunnelStack.cs
- src/IphoneFluent.AppleProtocol/Usbmux/UsbmuxClient.cs

**IphoneFluent.Clipboard**
- src/IphoneFluent.Clipboard/ClipboardInboxWriter.cs
- src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs
- src/IphoneFluent.Clipboard/ImageTranscoder.cs
- src/IphoneFluent.Clipboard/IphoneFluent.Clipboard.csproj
- src/IphoneFluent.Clipboard/LoopGuard.cs
- src/IphoneFluent.Clipboard/WindowsClipboardBridge.cs

**IphoneFluent.Media**
- src/IphoneFluent.Media/AudioOutputPresenter.cs
- src/IphoneFluent.Media/D3D11VideoPresenter.cs
- src/IphoneFluent.Media/MediaInterop.cs
- src/IphoneFluent.Media/IphoneFluent.Media.csproj

**Dokumen**
- SPEC.md.txt

**File test**
- TIDAK ADA. `glob **/*Test*` = 0 file. Tidak ada proyek test di repo.

## 2. Pemetaan SPEC (T1–T15)

### T1. Requirement check saat app dibuka — TIDAK SESUAI
- Pengecekan: `src/IphoneFluent.AppleProtocol/EnvironmentDiagnostics.cs:55-70` (`ProbeAsync`: usbmuxd, HEVC, H264, VC++) dan pembungkus `src/IphoneFluent.App/Services/EnvironmentDiagnostics.cs:14-24`.
- UI: `src/IphoneFluent.App/MainWindow.xaml.cs:730-745` (`ApplyEnvironmentReport`), tombol manual `MainWindow.xaml.cs:1548-1551`.
- Alasan TIDAK SESUAI: tidak ada satu prompt install yang mencakup semua yang kurang dengan progress. `NotifyStartupEnvironmentAsync` (`src/IphoneFluent.App/Services/IphoneControllerService.cs:1579-1603`) hanya menampilkan banner terpisah untuk HEVC dan usbmuxd; H264 dan VC++ yang kurang tidak diprompt saat start. Pengecekan diulang tiap halaman Settings dibuka (`MainWindow.xaml.cs:888`).

### T2. Pairing via USB — SESUAI
- Alur: `src/IphoneFluent.App/Services/IphoneControllerService.cs:1740-2020` (`RunUsbOnboardingWorkflowAsync`): reset → provision USB (Trust, Wi-Fi, DevMode, RemotePairing, DDI) → PIN (`:1912`) → Tailscale (`:1922`) → pairing Bluetooth (`:1932-1971`) → baru status `WaitingForUsbUnplug` (`:1990-2008`). Tiap langkah di-`await`.
- Modal cabut USB: teks `ConnectionModal` "Unplug USB Cable" (`MainWindow.xaml.cs:553`, `:569-577`), hanya setelah semua langkah selesai.
- Deteksi cabut: `UsbmuxClient.ListenAsync` (`src/IphoneFluent.AppleProtocol/Usbmux/UsbmuxClient.cs:165-205`), event diteruskan `TriggerUsbDetached` (`IphoneControllerService.cs:1670-1727`) → `HandleUsbDetachedAsync` (`:2100-2137`) → `ConnectWifiRecordAsync(maxAttempts:2)`. Tidak ada polling.
- Catatan: ada `Task.Delay(1300)` sebelum connect (`:2132-2133`) dan retry 1.4 s (`:2227`).

### T3. Koneksi mirror WiFi — TIDAK SESUAI
- Fallback local → Tailscale: `ConnectWifiRecordAsync` (`IphoneControllerService.cs:2139-2260`) → `ConnectionOrchestrator.ConnectWifiAsync` (`src/IphoneFluent.AppleProtocol/ConnectionOrchestrator.cs`).
- Auto-unlock PIN saat WiFi: `AttachLiveServicesLocked` (`IphoneControllerService.cs:2265-2460`, parameter `isWifiAutoUnlock`).
- Alasan TIDAK SESUAI: SPEC minta "Mute iPhone dan forward audio ke PC". Saat connect hanya audio yang diforward (`StartAudioForwardingAsync`, `IphoneControllerService.cs:591-617`); iPhone tidak di-mute. Mute hanya toggle manual `ToggleMuteAsync` (`:222-238`, HID Consumer Mute `:227`). Tidak ditemukan loop mute/unmute berulang untuk audio.

### T4. Input native — TIDAK SESUAI
- Touch: `MainWindow.xaml.cs:989-1035` → `SendTouchNormalizedAsync` (`IphoneControllerService.cs:1096-1160`) → `HidController` touch report.
- Alasan TIDAK SESUAI: jalur scroll memakai `Task.Delay(8/16/18/14)` berulang di `ExecuteScrollCommandAsync` (`IphoneControllerService.cs:1204,1214,1216,1218,1223,1232,1234`), dan swipe memakai step+delay (`HidController.SwipeAsync`, dipanggil `:1149`). SPEC melarang delay/sleep buatan.

### T5. Clipboard sync — TIDAK SESUAI
- Dua arah: `src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs` (`AttachAsync`, `AttachAsync` memanggil `StartWatchingAsync` `:129`).
- Loop guard: `src/IphoneFluent.Clipboard/LoopGuard.cs` dan self-write guard `WindowsClipboardBridge.cs:606-614` — ADA.
- Alasan TIDAK SESUAI: listener dimatikan saat stop mirror. `ExecuteSnapshotHardwareTeardownAsync` memanggil `_clipboardEngine.DetachAsync` (`IphoneControllerService.cs:2739`; `ClipboardSyncEngine.cs:177-200`). SPEC: "Selalu aktif selama app berjalan" dan "tetap aktif di semua state (mirror aktif, di tray)".

### T6. File yang tidak didukung protokol clipboard — TIDAK SESUAI
- Zip: `ClipboardSyncEngine.cs:492,674` (`ZipSingleFile`, `:710-740`), hanya saat `Uti == PlainData`.
- Alasan TIDAK SESUAI: file dibaca penuh ke memori: `WindowsClipboardBridge.cs:295` (`File.ReadAllBytesAsync`), `ClipboardSyncEngine.cs:446,484` (`File.ReadAllBytesAsync`), lalu di-zip ke `MemoryStream` (`:710`). Tidak ada streaming.
- Temp zip: tidak ada file temp zip (zip di memori), jadi tidak menumpuk.

### T7. Minimize, close, dan buka ulang — TIDAK SESUAI
- Close: `MainWindow.xaml.cs:1651-1671` (`AppWindow_Closing` → `HideToTrayAsync` → `Controller.DisconnectAsync` `:1676-1694`).
- Minimize: `WindowProcHook` WmSize (`MainWindow.xaml.cs:1580-1605`) → `PauseMirrorForMinimizeAsync` (`IphoneControllerService.cs:736-773`).
- Buka ulang: `ShowFromTrayAsync` (`MainWindow.xaml.cs:1699-1719`) → `ResumeMirrorAsync` (`IphoneControllerService.cs:712-734`) + `ResumeMirrorFromMinimizeAsync` (`:775-844`); instance kedua: `SingleInstanceGuard`.
- Alasan TIDAK SESUAI: minimize hanya mem-pause display stream (`PauseMirrorForMinimizeAsync` tidak lock iPhone dan tidak hentikan sesi/ANCS), sedangkan SPEC minta minimize menjalankan prosedur stop mirror seperti close.

### T8. Prosedur stop mirror — TIDAK SESUAI
- Implementasi tunggal: `ExecuteSnapshotHardwareTeardownAsync` (`IphoneControllerService.cs:2643-2773`), dipakai semua jalur (`DisconnectAsync` `:680-710`, `HandleConnectionLostAsync` `:2588-2641`, shutdown `:985`).
- Alasan TIDAK SESUAI:
  1. Urutan salah: `UnforwardAudio()` di `:2670` (paling awal), lalu dispose display `:2674-2687`, baru lock/undim `:2689-2731`.
  2. Langkah "unmute iPhone" tidak ada sama sekali.
  3. "Lock dulu baru undim" tidak terpenuhi: `HidController.LockScreenAsync` selalu memanggil `UndimScreenAsync` lebih dulu (`src/IphoneFluent.AppleProtocol/Services/HidController.cs:492-497`).
  4. Undim hanya jalan kalau `shouldAutoLock` dan `wasDimmed` (`IphoneControllerService.cs:2695-2725`) atau `else if (hid.IsScreenDimmed)` (`:2726-2735`).

### T9. Notifikasi Bluetooth — TIDAK SESUAI
- ANCS: `src/IphoneFluent.App/Services/AncsNotificationService.cs`; forward ke Windows: `WindowsNotificationForwarder.cs`; klik toast → `ShowFromWindowsNotification` (`MainWindow.xaml.cs:1378-1384`) → `ShowFromTrayThenOpenAsync` (`:1386-1390`).
- Alasan TIDAK SESUAI: klik item history tidak berfungsi. Handler ada (`NotificationsListView_ItemClick`, `MainWindow.xaml.cs:1360-1366`) tetapi `NotificationsListView` (`MainWindow.xaml:228-234`) tidak punya `IsItemClickEnabled="True"` / `ItemClick` — lihat BUG-01.

### T10. Notifikasi dan clipboard terus aktif — TIDAK SESUAI
- ANCS tetap hidup di tray: `DisconnectAsync` hanya `SetAutoConnectPaused(false)` (`IphoneControllerService.cs:683`); `ShutdownSynchronouslyOnExit` baru dispose (`:944-1015`).
- Alasan TIDAK SESUAI: clipboard listener ikut berhenti saat stop mirror (`IphoneControllerService.cs:2739`, `ClipboardSyncEngine.cs:177-200`).

### T11. Soft keyboard iPhone — TIDAK SESUAI
- Nonaktif saat mulai: `PrewarmKeyboardSurfaceAsync` + `RunKeyboardPresenceLoopAsync` (`IphoneControllerService.cs:2451-2454`, `:2796-2841`), `HidController.cs:1072-1130`.
- Alasan TIDAK SESUAI: tidak ada jalur pemulihan eksplisit. Loop berhenti hanya karena `ct` (app lifetime) atau `_hid` sudah diganti (`:2809-2813`), jadi saat crash/tidak normal tidak ada pelepasan state keyboard; `HidController.DisposeAsync` tidak memanggil pelepasan khusus.

### T12. USB dicolok saat sudah ada iPhone terpair — TIDAK SESUAI
- `RunUsbOnboardingWorkflowAsync` (`IphoneControllerService.cs:1740-2020`), `ResetAllAppStateForUsbSetupAsync` (`:2015-2040`).
- Alasan TIDAK SESUAI:
  1. Modal reset muncul untuk setiap colok USB, tidak hanya saat sudah ada iPhone terpair (`:1805`, tanpa cek `_vault.ListDevices()`).
  2. Membatalkan modal (No) tetap berefek: sesi wireless aktif sudah diteardown lebih dulu di `:1763-1779` sebelum `ConfirmResetAsync`.

### T13. IP — TIDAK SESUAI
- IP lokal dinamis: `ConnectionOrchestrator`/`MdnsDiscovery` (mDNS), `EnvironmentDiagnostics.GetActiveWifiIpv4Addresses`.
- Alasan TIDAK SESUAI: IP Tailscale dari settings tidak diutamakan. `ConnectWifiRecordAsync` memilih `fallbackTsIp = livePeerIp ?? prefs.DefaultTailscaleIp ?? record.TailscaleIp` (`IphoneControllerService.cs:2168-2181`), jadi `livePeerIp` menimpa pilihan settings (`DefaultTailscaleIp`).

### T14. iPhone dilock dari iPhone — TIDAK SESUAI
- Deteksi: presenter melaporkan black frame → `OnExternalBlackScreenChanged` (`IphoneControllerService.cs:2775-2800`).
- UI: `RefreshUiFromController` (`MainWindow.xaml.cs:501-512`, `:591-601`): blur, `LockIcon`/tooltip lock↔unlock, tombol lain (`iconEnabled`) dinonaktifkan, `BtnLockToggle` tetap aktif.
- Alasan TIDAK SESUAI: tidak ada alert saat lock terdeteksi dari iPhone. `OnExternalBlackScreenChanged` hanya log + blur + `RaiseStateChanged` (`:2782-2791`), tidak memanggil `RaiseBanner`.

### T15. Koneksi putus saat mirror — TIDAK SESUAI
- Retry: `HandleDisplayStreamLostAsync` (`IphoneControllerService.cs:2520-2610`): 5 percobaan, masing-masing menunggu 5 detik sebelum reconnect (`:2537-2544`).
- Alasan TIDAK SESUAI:
  1. Overlay teks "slow bandwidth, retrying" tidak ada di seluruh repo (pencarian string = 0 hasil).
  2. Tidak ada timer 30 detik dan tidak ada modal reconnect. Setelah 5 percobaan gagal → `HandleConnectionLostAsync` menampilkan banner/modal error "Connection to iPhone lost" (`:2595-2606`), bukan modal reconnect yang mencoba lagi.
  3. Selama 5 detik pertama sebelum percobaan pertama, tidak ada retry dan tidak ada overlay.

## 3. Temuan

### [BUG-01] BUG - Klik item history notifikasi tidak pernah terpanggil
- Lokasi: src/IphoneFluent.App/MainWindow.xaml:228-234, src/IphoneFluent.App/MainWindow.xaml.cs:1360-1366
- Masalah: Handler `NotificationsListView_ItemClick` ada, tetapi `ListView` tidak mengaktifkan `IsItemClickEnabled` dan tidak mengikat `ItemClick`. Klik item history tidak melakukan apa-apa (melanggar T9).
- Akar masalah: Event handler ditulis di code-behind tanpa didaftarkan di XAML.
- Perbaikan: Tambah `IsItemClickEnabled="True"` dan `ItemClick="NotificationsListView_ItemClick"` pada `NotificationsListView`.
- Efek ke jumlah kode: tetap (2 properti XAML ditambah)

### [BUG-02] BUG - Pilih No pada modal reset USB tetap memutus sesi aktif
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:1763-1779, 1805-1824
- Masalah: Sesi wireless yang sedang berjalan sudah diteardown sebelum user menjawab konfirmasi. Jika user menolak (No), sesi sudah hilang (melanggar T12 "No: tidak ada efek samping").
- Akar masalah: Teardown diletakkan sebelum `ConfirmResetAsync`.
- Perbaikan: Pindahkan blok teardown (`_transitionLock` + `TeardownActiveSessionLocked`) ke setelah `if (!confirmed) return;`, tepat sebelum `ResetAllAppStateForUsbSetupAsync`.
- Efek ke jumlah kode: tetap (blok dipindah)

### [BUG-03] BUG - Lock dari iPhone tidak memunculkan alert
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:2775-2800, src/IphoneFluent.App/MainWindow.xaml.cs:501-512
- Masalah: Saat lock terdeteksi dari iPhone, hanya blur dan state yang berubah. Alert ke PC tidak muncul (melanggar T14).
- Akar masalah: `OnExternalBlackScreenChanged` tidak memanggil kanal notifikasi UI (`RaiseBanner`).
- Perbaikan: Di cabang `locked` pertama (`:2782-2791`), tambah `RaiseBanner("iPhone locked on device.", InfoBarSeverityKind.Info)` supaya muncul di InfoBar non-blocking.
- Efek ke jumlah kode: bertambah (1 baris)

### [BUG-04] BUG - Urutan prosedur stop salah dan langkah unmute hilang
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:2670, 2689-2735; src/IphoneFluent.AppleProtocol/Services/HidController.cs:492-497
- Masalah: `UnforwardAudio` jalan pertama, undim terjadi sebelum lock, dan tidak ada unmute iPhone (melanggar T8).
- Akar masalah: Teardown menyusun langkah sesuai implementasi lama (display dulu), dan `LockScreenAsync` menggabungkan undim+lock.
- Perbaikan: Di `ExecuteSnapshotHardwareTeardownAsync`, urutkan: `hid.LockScreenAsync` tanpa undim (tambah parameter `undimFirst:false` di `LockScreenAsync` atau panggil `SendPowerLock` langsung) → `hid.UnmuteIfSilentAsync` (HID Mute bila `_isIphoneSilent`) → `hid.UndimScreenAsync` → `UnforwardAudio()` → dispose display/orientation/hid/session. `UnforwardAudio` dipindah setelah blok HID. Tidak ada cara lebih sederhana karena SPEC mengunci urutan dan tiap langkah harus ditunggu; flag `undimFirst` hanya satu parameter untuk memisahkan undim dari lock.
- Efek ke jumlah kode: bertambah (~10 baris)

### [BUG-05] BUG - T15 tidak punya overlay, timer 30 detik, atau modal reconnect
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:2520-2610, src/IphoneFluent.App/MainWindow.xaml
- Masalah: Tidak ada overlay "slow bandwidth, retrying", tidak ada timer 30 detik, dan kegagalan berakhir di banner `HandleConnectionLostAsync`, bukan modal reconnect (melanggar T15).
- Akar masalah: Retry loop dirancang sebagai 5×5 detik lalu berhenti, tanpa state UI overlay/timer.
- Perbaikan: Tambah state di controller: `_streamLostAtUtc`, `IsStreamRetrying`; di `HandleDisplayStreamLostAsync` retry berulang tiap 5 detik sampai pulih atau `now - _streamLostAtUtc >= 30 s`; setelah 30 s panggil `RaiseBanner` bermode reconnect dan tetap retry; reset state saat `TryReconnectDisplayStreamAsync` sukses. Di `MainWindow.xaml` tambah `TextBlock` overlay kecil di tengah atas `MirrorStageBorder` yang terlihat saat `IsStreamRetrying`. State baru diperlukan karena SPEC mensyaratkan timer 30 detik dari awal putus dan pembatalan saat pulih; satu timestamp + satu bool cukup.
- Efek ke jumlah kode: bertambah (~45 baris)

### [BUG-06] BUG - IP Tailscale dari settings dikalahkan peer live
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:2168-2185
- Masalah: `livePeerIp` dipilih lebih dulu daripada `prefs.DefaultTailscaleIp`, sehingga IP yang dipilih di settings diabaikan bila ada peer online lain (melanggar T13).
- Akar masalah: Urutan fallback salah.
- Perbaikan: Ubah urutan menjadi `prefs.DefaultTailscaleIp ?? livePeerIp ?? record.TailscaleIp`.
- Efek ke jumlah kode: tetap (satu baris diubah)

### [BUG-07] BUG - Clipboard berhenti saat stop mirror
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:2739, src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:177-200
- Masalah: Setiap teardown memanggil `_clipboardEngine.DetachAsync(...)`, jadi sync clipboard mati saat stop mirror / di tray (melanggar T5 dan T10).
- Akar masalah: Listener clipboard PC diikat ke siklus hidup sesi mirror, bukan ke siklus hidup aplikasi.
- Perbaikan: Di `ExecuteSnapshotHardwareTeardownAsync` jangan panggil `DetachAsync`; panggil hanya di `ShutdownSynchronouslyOnExit`/`DisposeAsync`. Di dalam `ClipboardSyncEngine`, saat sesi iPhone tidak ada, hentikan hanya `_session` (upload/push) sambil tetap `_pcBridge.StartWatchingAsync()` aktif; `AttachAsync` berikutnya cukup mengganti sesi.
- Efek ke jumlah kode: berkurang (~5 baris, satu panggilan dihapus)

### [POTENSI-BUG-01] POTENSI-BUG - Stream bitmap clipboard di-dispose setelah SetContent
- Lokasi: src/IphoneFluent.Clipboard/WindowsClipboardBridge.cs:637-643, 671-680
- Masalah: `using var ras` (InMemoryRandomAccessStream) ditutup ketika lambda selesai, setelah `SetContent`/`Flush`. Bila aplikasi lain membaca bitmap secara lazy dari `RandomAccessStreamReference`, stream sudah tertutup.
- Akar masalah: Stream referensi tidak dijaga sampai konsumen clipboard selesai membaca.
- Perbaikan: Jangan pakai `using var ras`; simpan referensi stream pada field dan dispose saat penulisan berikutnya (`BeginSelfWrite`/`EndSelfWrite`) atau saat window ditutup.
- Efek ke jumlah kode: bertambah (~8 baris)

### [POTENSI-BUG-02] POTENSI-BUG - Semua exception XAML ditelan
- Lokasi: src/IphoneFluent.App/App.xaml.cs:113-124
- Masalah: `OnXamlUnhandledException` selalu set `e.Handled = true` untuk semua exception, sehingga bug UI tidak terlihat dan state bisa setengah jadi.
- Akar masalah: Penanganan dipakai untuk menjaga sesi hidup, bukan untuk memulihkan state yang gagal.
- Perbaikan: Tetap log crash, tapi hanya `Handled = true` untuk exception yang memang bisa dipulihkan (misalnya `COMException`/`UnauthorizedAccessException` dari dialog); biarkan exception lain memicu shutdown terproteksi.
- Efek ke jumlah kode: tetap (satu kondisi filter ditambah)

### [POTENSI-BUG-03] POTENSI-BUG - Loop keyboard menelan error dan tidak memulihkan state saat stop tidak normal
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:2796-2841, src/IphoneFluent.AppleProtocol/Services/HidController.cs:1109-1130
- Masalah: Kegagalan `PulseKeyboardPresenceAsync` di-`catch {}` tanpa log, dan tidak ada pemulihan eksplisit saat sesi berhenti tidak normal (crash/putus), hanya mengandalkan putusnya HID.
- Akar masalah: Status keyboard tidak dilacak terpisah dari objek `HidController` yang dibuang.
- Perbaikan: Tambah `hid.ReleaseKeyboardPresenceAsync()` yang idempoten dan panggil di teardown, serta log kegagalan pulse pertama kali (`RaiseLog`) agar tidak diam-diam.
- Efek ke jumlah kode: bertambah (~12 baris)

### [RACE-01] RACE - Handler GATT ANCS `async void` tanpa penjaga reentrancy
- Lokasi: src/IphoneFluent.App/Services/AncsNotificationService.cs:1763-1833, 1834-1895
- Masalah: Dua callback GATT berupa `async void`; notifikasi GATT beruntun bisa masuk bersamaan dan memodifikasi state/collection yang sama.
- Akar masalah: Event GATT diproses langsung di handler tanpa antrean serial.
- Perbaikan: Ganti `async void` menjadi handler yang menaruh payload ke `Channel`/antrean dan diproses satu worker, sehingga `async void` hanya berisi `TryWrite`.
- Efek ke jumlah kode: bertambah (~15 baris)

### [POTENSI-RACE-01] POTENSI-RACE - StopWatchingAsync timeout lalu jatuh ke StopWatchingImmediateNoDispatch
- Lokasi: src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:180-194
- Masalah: Jika dispatch UI lambat >250 ms, fallback `StopWatchingImmediateNoDispatch` berjalan sementara lambda `StopWatchingAsync` lama masih mungkin dieksekusi; saat `AttachAsync` berikutnya mendaftar ulang, urutannya bisa dibalik.
- Akar masalah: Dua jalur penghentian dengan state `_stopped` bersama tanpa serialisasi.
- Perbaikan: Selalu jalankan start/stop lewat satu `Task` antrean di UI (`_runOnUiAsync`) tanpa `WaitAsync`+fallback; ini menghapus `StopWatchingImmediateNoDispatch` sepenuhnya.
- Efek ke jumlah kode: berkurang (~10 baris)

### [POTENSI-RACE-02] POTENSI-RACE - ShowFromTray memanggil dua resume sekaligus
- Lokasi: src/IphoneFluent.App/MainWindow.xaml.cs:1716-1717, src/IphoneFluent.App/Services/IphoneControllerService.cs:712-734, 775-844
- Masalah: `ShowFromTrayAsync` memanggil `ResumeMirrorAsync()` lalu `ResumeMirrorFromMinimizeAsync()`; bila `WmSize` restore juga memicu yang kedua, dua alur restart stream bisa berjalan bersamaan.
- Akar masalah: Dua method resume dipisah padahal hanya satu yang relevan per kondisi.
- Perbaikan: Buat satu `ResumeMirrorAsync` yang di dalam `_transitionLock` memilih: jika `_isMirrorPaused` → restart display; jika `_session == null` → connect WiFi. Panggil satu kali dari `ShowFromTrayAsync` dan dari `WmSize`.
- Efek ke jumlah kode: berkurang (~15 baris)

### [PERFORMA-01] PERFORMA - Pengecekan environment diulang tiap Settings dibuka
- Lokasi: src/IphoneFluent.App/MainWindow.xaml.cs:888, src/IphoneFluent.App/Services/IphoneControllerService.cs:647-652
- Masalah: `RefreshEnvironmentAsync` memanggil `ProbeAsync` penuh (proses WMI/service + enumerate MFT) setiap kali halaman Settings dibuka (melanggar T1 "tidak ada pengecekan diulang tanpa perlu").
- Akar masalah: Tidak ada cache hasil probe.
- Perbaikan: Simpan `EnvironmentReport` terakhir di controller; `RefreshEnvironmentAsync` hanya probe ulang jika dipanggil manual (`force:true` dari tombol Re-Check) atau belum pernah probe.
- Efek ke jumlah kode: tetap (~4 baris)

### [PERFORMA-02] PERFORMA - Retry delay tetap di setiap perubahan clipboard
- Lokasi: src/IphoneFluent.Clipboard/WindowsClipboardBridge.cs:149-151, 177-179, 714-718
- Masalah: `CaptureCurrentAsync`/`TryWriteWin32WithRetryAsync` memakai loop retry dengan `Task.Delay(50/55)` pada setiap perubahan clipboard; clipboard yang sedang dikunci aplikasi lain menambah latensi 200-300 ms.
- Akar masalah: Retry berbasis waktu tetap, bukan backoff singkat atau retry hanya saat kegagalan nyata.
- Perbaikan: Gabungkan tiga loop retry menjadi satu helper `RetryClipboardAsync(Func<bool>)` dengan 2 percobaan dan delay 20 ms.
- Efek ke jumlah kode: berkurang (~20 baris)

### [RESOURCE-01] RESOURCE - StopWatchingImmediateNoDispatch tidak melepas listener
- Lokasi: src/IphoneFluent.Clipboard/WindowsClipboardBridge.cs:130-133, src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:193, 1600
- Masalah: `StopWatchingImmediateNoDispatch` hanya set `_stopped = true`; `RemoveClipboardFormatListener` dan `WinClipboard.ContentChanged -= ...` tidak pernah dipanggil. Di jalur `allowUiDispatch:false` (shutdown) dan fallback timeout, listener Win32 tetap terpasang sampai window hancur.
- Akar masalah: Penghentian tanpa dispatch sengaja tidak menyentuh API UI, tetapi tidak ada jalur pelepasan lain.
- Perbaikan: Simpan `_pendingDetach = true`; di `DetachWindowHandle` (dipanggil `UninstallEndSessionHook` di `MainWindow.xaml.cs:1594`) dan di awal `StartWatchingAsync` lakukan pelepasan Win32 secara sinkron. Hapus metode `StopWatchingImmediateNoDispatch` setelah keduanya memakai `StopWatchingAsync` di UI.
- Efek ke jumlah kode: berkurang (~8 baris)

### [RESOURCE-02] RESOURCE - File clipboard dibaca penuh ke memori
- Lokasi: src/IphoneFluent.Clipboard/WindowsClipboardBridge.cs:295, src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:446, 484, 674, 710-740
- Masalah: File besar dibaca `File.ReadAllBytesAsync` lalu di-zip ke `MemoryStream` utuh (melanggar T6 "tidak membaca seluruh file ke memori jika bisa di-stream").
- Akar masalah: API payload memakai `byte[]`, bukan stream.
- Perbaikan: Tambah overload `SendFileFromPathAsync(string path)` di engine yang membuka `FileStream` dan memakai `ZipArchive` dengan `CreateEntryFromFile` ke stream jaringan/temp file; pertahankan `byte[]` hanya untuk payload kecil.
- Efek ke jumlah kode: bertambah (~30 baris)

### [RESOURCE-03] RESOURCE - Dua cache ikon aplikasi terpisah
- Lokasi: src/IphoneFluent.App/Services/AncsNotificationService.cs:21, 114
- Masalah: Ada dua instance statis `AppIconService` (`IconService` dan `ToastIconCache`) dengan cache/direktori dan pruning sendiri.
- Akar masalah: Kode toast ditulis terpisah dari item history.
- Perbaikan: Hapus `ToastIconCache` dan pakai `NotificationHistoryItem.IconService` (atau satu static di `AppIconService`).
- Efek ke jumlah kode: berkurang (~3 baris)

### [RESOURCE-04] RESOURCE - DDI Cryptex dibaca penuh ke memori
- Lokasi: src/IphoneFluent.AppleProtocol/Ddi/CryptexdClient.cs:56-59
- Masalah: `Image.dmg`, trustcache, info, root_hash dibaca penuh dengan `File.ReadAllBytesAsync`, lalu dipegang bersama selama upload.
- Akar masalah: `SendFileTransferAsync` menerima `byte[]`.
- Perbaikan: Tambah overload `SendFileTransferAsync(ulong, string path, ...)` yang mengirim `FileStream` per chunk; `InstallDdiAsync` hanya membaca path (ukuran via `FileInfo.Length`).
- Efek ke jumlah kode: bertambah (~20 baris)

### [LOGIC-01] LOGIC-BERBELIT - Restart stream diduplikasi di dua method
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:775-844, 846-935
- Masalah: `ResumeMirrorFromMinimizeAsync` dan `TryReconnectDisplayStreamAsync` sama-sama menukar `_displaySession`, dispose lama, `ResetStream`, `DisplayMediaStreamSession.StartAsync`, reset buffer audio, pasang event, jalankan lock monitor, `RequestKeyframeAsync`. ~50 baris duplikat.
- Akar masalah: Dua fitur tumbuh terpisah tanpa helper bersama.
- Perbaikan: Ekstrak `private async Task<bool> RestartDisplayStreamAsync(IphoneSession session, DisplayMediaStreamSession? expectedFaulted, CancellationToken ct)`; kedua method memanggil helper itu (lihat juga POTENSI-RACE-02).
- Efek ke jumlah kode: berkurang (~45 baris)

### [LOGIC-02] LOGIC-BERBELIT - StartWatchingAsync bercabang tanpa manfaat
- Lokasi: src/IphoneFluent.Clipboard/WindowsClipboardBridge.cs:88-113
- Masalah: Jika listener Win32 aktif, method unsubscribe WinRT lalu return; jika tidak, unsubscribe lalu subscribe lagi. Dua jalur berbeda dengan hasil sama.
- Akar masalah: Sisa dua implementasi listener (Win32 dan WinRT) digabung.
- Perbaikan: Satu jalur: di UI thread, jika `_clipboardHwnd != 0` daftarkan Win32 dan `return`; selain itu subscribe WinRT. Hapus unsubscribe ganda.
- Efek ke jumlah kode: berkurang (~8 baris)

### [LOGIC-03] LOGIC-BERBELIT - ToggleLockCoreAsync bercabang panjang dengan delay tetap
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:270-355
- Masalah: Satu method berisi unlock dengan PIN, unlock swipe, lock, dengan `Task.Delay(320)` (`:294`), `Task.Delay(900)` (`:309`), dan beberapa `SuppressExternalLockTransitions` (`:276`, `:310-330`, `:353-355`).
- Akar masalah: Urutan HID unlock ditulis inline dan disinkronkan lewat delay tetap.
- Perbaikan: Pindahkan sekuens ke `HidController.TryAutoUnlockWithPinAsync` (sudah ada) dan hapus delay yang menjadi tanggung jawab HidController; sisakan satu panggilan di controller.
- Efek ke jumlah kode: berkurang (~25 baris)

### [TAMBALAN-01] TAMBALAN - Jendela suppression menutupi race deteksi lock
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:276, 353-355, 310-330; src/IphoneFluent.AppleProtocol/Services/HidController.cs:472-530
- Masalah: Deteksi lock dari frame hitam dimatikan 1.2–9 detik di sekitar aksi HID lock/unlock untuk mencegah state salah. Ini menutupi gejala, bukan penyebab: detektor bingung antara frame lock yang legitimate dan efek transisi HID.
- Akar masalah: Presenter tidak tahu sedang ada aksi lock/unlock yang dikendalikan controller, jadi race diselesaikan dengan timer buta.
- Perbaikan: Ganti `SuppressExternalLockTransitions(ms)` dengan penanda state eksplisit (`BeginControllerLockAction()`/`EndControllerLockAction()`) yang hanya menahan transisi selama aksi HID aktif, lalu detektor langsung percaya frame setelah aksi selesai.
- Efek ke jumlah kode: tetap (~10 baris diganti)

### [TAMBALAN-02] TAMBALAN - Undim-duluan + delay settle di LockScreenAsync
- Lokasi: src/IphoneFluent.AppleProtocol/Services/HidController.cs:472-530
- Masalah: `LockScreenAsync` selalu `UndimScreenAsync` dulu lalu menunggu `postUndimSettleMs` (default `PostUndimSettleMs`) sebelum PowerLock, untuk menghindari efek samping iOS saat layar redup. Ini timing workaround dan melanggar urutan T8.
- Akar masalah: PowerLock dikirim saat layar masih dim, yang di iOS berperilaku beda.
- Perbaikan: Pisahkan fungsi: `PowerLockAsync` murni kirim PowerLock; pemanggil (teardown, tombol lock) menentukan sendiri urutan sesuai SPEC. Hapus delay settle yang tidak lagi diperlukan untuk lock.
- Efek ke jumlah kode: berkurang (~12 baris)

### [TAMBALAN-03] TAMBALAN - Pulse HID keyboard berulang untuk menahan state external keyboard
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:2451-2454, 2796-2841; src/IphoneFluent.AppleProtocol/Services/HidController.cs:1072-1130
- Masalah: Loop mengirim pulse HID tiap `KeyboardPresencePulseMs` untuk meyakinkan iOS keyboard eksternal masih terpasang. Komentar di `:2832-2836` sendiri menyebut "One prewarm tap at connect was not enough".
- Akar masalah: Sesi HID keyboard tidak mempertahankan diri (idle timeout), sehingga gejala ditambal dengan pulse berkala.
- Perbaikan: Cari penyebab idle/drop di `EnsureKeyboardSurfaceLockedAsync` (misalnya laporan HID yang tidak di-poll atau interval terlalu panjang), perbaiki di sana; setelah itu hapus `RunKeyboardPresenceLoopAsync` dan `PulseKeyboardPresenceAsync`.
- Efek ke jumlah kode: berkurang (~60 baris)

### [DEAD-CODE-01] DEAD-CODE - Hook test tanpa proyek test
- Lokasi: src/IphoneFluent.AppleProtocol/Services/HidController.cs:132
- Masalah: `CreateForTesting` tidak dipanggil di mana pun (pencarian repo = hanya definisi).
- Akar masalah: Test dihapus/direncanakan, kode produksi tertinggal.
- Perbaikan: Hapus `CreateForTesting` beserta parameter/factory yang hanya dipakainya, atau tambahkan proyek test (lihat TEST-NGAWUR-01).
- Efek ke jumlah kode: berkurang (~10 baris)

### [DEAD-CODE-02] DEAD-CODE - Riwayat clipboard disimpan tanpa konsumen UI
- Lokasi: src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:1554-1590
- Masalah: `History` diisi dan dipangkas (termasuk penyalinan payload hingga 4 MB), tetapi `MainWindow` tidak pernah membaca `History` atau berlangganan `ItemSynced` (pencarian `History|ClipboardEngine` di `MainWindow.xaml.cs` = 0).
- Akar masalah: Fitur UI riwayat clipboard tidak ada, tetapi engine tetap menyimpannya.
- Perbaikan: Hapus `History`, `AddHistory`, konstanta batas payload, dan pemanggilannya (7 lokasi di `ClipboardSyncEngine.cs:398,622,658,702,1218,1260,1285`).
- Efek ke jumlah kode: berkurang (~60 baris)

### [TEST-NGAWUR-01] TEST-NGAWUR - Tidak ada test untuk perilaku SPEC T1–T15
- Lokasi: src/IphoneFluent.AppleProtocol/IphoneFluent.AppleProtocol.csproj:13, src/IphoneFluent.App.Core/IphoneFluent.App.Core.csproj:12, src/IphoneFluent.Clipboard/IphoneFluent.Clipboard.csproj, src/IphoneFluent.Media/IphoneFluent.Media.csproj, src/IphoneFluent.AppleProtocol/Services/HidController.cs:132
- Masalah: `InternalsVisibleTo` menunjuk `IphoneFluent.Protocol.Tests` yang tidak ada di repo; tidak ada proyek/file test sama sekali (`glob **/*Test*` = 0). Tidak ada satu pun perilaku T1–T15 yang teruji; hook `CreateForTesting` tidak terpakai.
- Akar masalah: Proyek test tidak pernah dibuat/di-commit, sementara izin internal test dibiarkan di empat csproj.
- Perbaikan: Tambah satu proyek `IphoneFluent.Protocol.Tests` yang menguji perilaku SPEC yang paling berisiko tanpa mock berlebihan: urutan `ExecuteSnapshotHardwareTeardownAsync` (T8), `HandleDisplayStreamLostAsync` timer/overlay (T15), seleksi `fallbackTsIp` (T13), `ZipSingleFile` hanya untuk `PlainData` (T6), dan `LoopGuard` (T5). Jika tidak dibuat, hapus keempat `InternalsVisibleTo` dan `CreateForTesting`.
- Efek ke jumlah kode: bertambah (proyek test baru) / atau berkurang (~8 baris jika izin test dihapus)

## 3b. Temuan audit lanjutan

### [BUG-08] BUG - Tombol keyboard tetap dikirim saat iPhone terkunci dan menghapus status lock
- Lokasi: src/IphoneFluent.App/MainWindow.xaml.cs:1193-1222, src/IphoneFluent.AppleProtocol/Services/HidController.cs:651-660, 683-693
- Masalah: `ForwardKey` tidak memeriksa `IsIphoneLocked`/`IsUnlocking`. Selain itu setiap key-down di `SendKeyboardKeyAsync` dan `SendKeyboardUsagesAsync` men-set `_isLockedByController = false`. Akibatnya status lock internal hilang; teardown berikutnya mengirim PowerLock lagi (`needsLockTap = !hid.IsLockedByController`) yang bisa membangunkan iPhone. Ini melanggar T8 dan T14 (state tombol harus konsisten).
- Akar masalah: Status lock dicampur dengan status aktivitas keyboard tanpa alasan.
- Perbaikan: Tambah cek `Controller.IsIphoneLocked || Controller.IsUnlocking` di `ForwardKey`. Hapus baris `_isLockedByController = false` di `SendKeyboardKeyAsync:659` dan `SendKeyboardUsagesAsync:691`; status lock hanya diubah oleh `LockScreenAsync`, `ClearLockState`, dan `OnExternalBlackScreenChanged`.
- Efek ke jumlah kode: berkurang (~4 baris)

### [POTENSI-BUG-04] POTENSI-BUG - Scroll yang dibatalkan saat lock meninggalkan jari menempel di layar
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:1161-1165, src/IphoneFluent.App/MainWindow.xaml.cs:1140-1147
- Masalah: Saat lock terdeteksi di tengah gesture, tick timer memanggil `CancelActiveTrackpadScroll()` yang mengirim perintah release lewat `ExecuteScrollCommandAsync`. Fungsi itu langsung `return` karena `IsIphoneLocked` true, jadi touch-up tidak pernah dikirim.
- Akar masalah: Pemeriksaan lock diletakkan sebelum perintah release.
- Perbaikan: Di `ExecuteScrollCommandAsync`, izinkan perintah `BrakeAndRelease`/release sebelum cek `IsIphoneLocked` (hanya `BeginAndMove`/`Move`/`ResetRunwayAndMove` yang digerbang lock).
- Efek ke jumlah kode: tetap (satu kondisi dipindah)

### [POTENSI-BUG-05] POTENSI-BUG - Kegagalan aksi UI ditelan tanpa pesan
- Lokasi: src/IphoneFluent.App/MainWindow.xaml.cs:1235-1248
- Masalah: `RunUiActionAsync` memakai `catch (Exception ex) when (errorPrefix is not null)` lalu `catch { Debug.WriteLine }`. Semua tombol yang tidak memberi `errorPrefix` (Rotate, Mute, Lock, Reconnect BLE, aksi notifikasi) gagal diam-diam.
- Akar masalah: Dua catch terpisah, jalur default hanya debug output.
- Perbaikan: Gabungkan jadi satu catch yang selalu `ShowBanner($"{errorPrefix ?? "Action failed"}: {ex.Message}", Warning)`.
- Efek ke jumlah kode: berkurang (~4 baris)

### [POTENSI-BUG-06] POTENSI-BUG - Root toast dilepas sebelum toast dihapus dari history
- Lokasi: src/IphoneFluent.App/Services/WindowsNotificationForwarder.cs:119-132
- Masalah: `DismissToast` menghapus toast dari `_activeToasts` (root) lalu memanggil `History.Remove`. Jika `Remove` melempar exception (COM error), toast masih tampil tetapi root sudah hilang; handler `Activated` bisa di-GC dan klik toast tidak menghasilkan apa-apa (T9).
- Akar masalah: Urutan pelepasan root dan penghapusan history terbalik.
- Perbaikan: Panggil `History.Remove` lebih dulu, lalu `_activeToasts.TryRemove` di blok yang sama; biarkan event `Dismissed` yang menjadi jalur pelepasan utama.
- Efek ke jumlah kode: tetap (urutan baris ditukar)

### [POTENSI-BUG-07] POTENSI-BUG - Kegagalan keepalive clipboard tidak pernah dilaporkan
- Lokasi: src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:878-985
- Masalah: Di `KeepaliveLoopAsync`, kegagalan `PullAsync` dan `SetAutoNotifyAsync` ditangkap lalu `ReopenClientsLockedAsync` dipanggil di dalam `catch` kosong. Jika reopen juga gagal, tidak ada `SyncWarning`, log, atau status. Listener bisa mati diam-diam (melanggar T10).
- Akar masalah: Hanya listener push yang melaporkan `SyncWarning`; jalur keepalive tidak punya pelaporan.
- Perbaikan: Di tiap catch, panggil `SyncWarning?.Invoke(...)` sekali (pakai flag `warnedDrop` yang sudah ada) dan simpan pesan error terakhir.
- Efek ke jumlah kode: bertambah (~6 baris)

### [RACE-02] RACE - Teardown shutdown berjalan tanpa lock transisi
- Lokasi: src/IphoneFluent.App/Services/IphoneControllerService.cs:967-986
- Masalah: Jika `_transitionLock.WaitAsync(650 ms)` gagal, `RunShutdownCoreAsync` langsung memanggil `ExecuteSnapshotHardwareTeardownAsync` tanpa lock, sementara transisi lain masih memakai `_hid`/`_session`/`_displaySession`. Dua teardown paralel bisa men-dispose objek yang sama dan membuat langkah T8 gagal sebagian.
- Akar masalah: Kode memilih jalan pintas tanpa lock saat timeout.
- Perbaikan: Saat lock tidak didapat, cukup log dan keluar; biarkan transisi yang sedang berjalan yang menuntaskan stop, atau tunggu lock tanpa batas dengan timeout total shutdown.
- Efek ke jumlah kode: berkurang (~5 baris)

### [PERFORMA-03] PERFORMA - Dedupe OPACK O(n^2) dengan Equals dalam
- Lokasi: src/IphoneFluent.AppleProtocol/Security/OpackCodec.cs:217-224
- Masalah: `Remember` memakai `interned.Contains(val)` yang membandingkan `PlistValue` secara dalam (termasuk array/dictionary) untuk setiap node. Payload besar menjadi kuadratik.
- Akar masalah: Tidak ada indeks hash terpisah untuk tabel interned.
- Perbaikan: Simpan `HashSet<PlistValue>` pendamping di samping `List<PlistValue>`; cek hash set O(1), tetap tambahkan ke list untuk back-reference index.
- Efek ke jumlah kode: bertambah (~3 baris)

### [PERFORMA-04] PERFORMA - DayItems difilter ulang seluruhnya tiap perubahan Items
- Lokasi: src/IphoneFluent.App/Services/AncsNotificationService.cs:163-168, 246-283
- Masalah: Setiap `Items.CollectionChanged` memicu `RefreshDayFilter` yang memfilter, mengurutkan, dan rebuild `DayItems` untuk semua item di UI thread. Notifikasi masuk beruntun membuat kerja O(n log n) per notifikasi.
- Akar masalah: Filter dihitung ulang dari awal, bukan update tambahan.
- Perbaikan: Di handler `CollectionChanged`, jika item baru tanggalnya sama dengan `SelectedDay`, sisipkan item itu ke posisi urut `DayItems`; rebuild penuh hanya saat ganti hari atau load history.
- Efek ke jumlah kode: tetap (~10 baris berubah)

### [PERFORMA-05] PERFORMA - SavePersistedHistory menyalin dan memangkas history di UI thread
- Lokasi: src/IphoneFluent.App/Services/AncsNotificationService.cs:2100-2117
- Masalah: `SavePersistedHistory` dipanggil dari dalam `RunOnUi` dan menjalankan `PruneExpiredItems(Items.ToList(), ...)` di UI thread sebelum worker menulis JSON.
- Akar masalah: Snapshot dan pruning digabung dalam satu fungsi yang dipanggil dari callback UI.
- Perbaikan: Ambil `Items.ToList()` saja di UI; pindahkan `PruneExpiredItems` ke `HistoryPersistLoopAsync` sebelum `WriteHistorySnapshotLocked`.
- Efek ke jumlah kode: tetap (satu baris dipindah)

### [DEAD-CODE-03] DEAD-CODE - SessionLogWriter.Flush tidak dipakai dan busy-wait
- Lokasi: src/IphoneFluent.App.Core/SessionLogWriter.cs:66-73, src/IphoneFluent.App/Services/IphoneControllerService.cs:441, 3135, 3217
- Masalah: `Flush` tidak dipanggil di mana pun (hanya `StartSession`, `Enqueue`, `DisposeAsync` yang dipakai). Isinya juga busy-wait `Thread.Sleep(10)` sampai timeout.
- Akar masalah: Sisa API yang tidak dibutuhkan karena `DisposeAsync` sudah menunggu worker.
- Perbaikan: Hapus method `Flush` dan field `_pendingCount` yang hanya dipakai untuknya.
- Efek ke jumlah kode: berkurang (~12 baris)

### [DEAD-CODE-04] DEAD-CODE - Field ConnectedDeviceInfo tidak pernah dibaca
- Lokasi: src/IphoneFluent.AppleProtocol/ConnectionOrchestrator.cs:44-52, 668-677
- Masalah: `ProductVersion`, `Ecid`, dan `DeveloperModeEnabled` ditulis (untuk WiFi diisi `string.Empty`, `0`, `true` dummy) tetapi tidak dibaca di mana pun (pencarian hanya menemukan deklarasi dan konstruksi).
- Akar masalah: Data USB disalin ke bentuk yang sama untuk WiFi walau tidak dipakai.
- Perbaikan: Hapus tiga field itu dari record dan dari kedua pemanggil konstruktor.
- Efek ke jumlah kode: berkurang (~6 baris)

### [DEAD-CODE-05] DEAD-CODE - Handler KeyDown/KeyUp kosong pada TouchOverlay
- Lokasi: src/IphoneFluent.App/MainWindow.xaml:79-80, src/IphoneFluent.App/MainWindow.xaml.cs:1190-1191
- Masalah: `TouchOverlay_KeyDown` dan `TouchOverlay_KeyUp` tidak berisi apa pun, tetapi tetap terpasang di XAML. Input keyboard sudah ditangani `RootGrid_PreviewKeyDown/Up`.
- Akar masalah: Handler lama ditinggalkan saat input dipindah ke RootGrid.
- Perbaikan: Hapus kedua atribut di XAML dan kedua method kosong.
- Efek ke jumlah kode: berkurang (~4 baris)

### [TAMBALAN-04] TAMBALAN - Prewarm menekan tombol modifier (Right GUI/0xE5) untuk menyembunyikan keyboard iOS
- Lokasi: src/IphoneFluent.AppleProtocol/Services/HidController.cs:1072-1096
- Masalah: `PrewarmKeyboardSurfaceAsync` mengirim laporan dengan usage `0xE5` (Right GUI) ditekan lalu dilepas agar iOS menganggap keyboard eksternal ada. Tombol modifier bisa memicu shortcut iOS dan merupakan workaround untuk state keyboard.
- Akar masalah: Sesi virtual HID keyboard tidak dipertahankan setelah attach, sehingga harus dipancing dengan keypress sintetik.
- Perbaikan: Kirim laporan keyboard kosong non-modifier (usage 0) atau perbaiki `EnsureKeyboardSurfaceLockedAsync` agar layanan keyboard tetap terdaftar tanpa keypress; setelah itu hapus penekanan `0xE5` dan delay 50 ms.
- Efek ke jumlah kode: berkurang (~8 baris)

## 3c. Temuan audit lanjutan (audio, display, XPC, pasteboard, auto-unlock)

### [RESOURCE-06] RESOURCE - WinMmAudioPlayer.Dispose bocor jika waveOutClose gagal
- Lokasi: src/IphoneFluent.Media/AudioOutputPresenter.cs:573-623
- Masalah: Jika `waveOutClose` mengembalikan kode bukan 0, `closeOk` false, sehingga pinned buffer dan header native tidak dibebaskan (komentar sengaja memilih leak daripada corrupt). Ini adalah kebocoran memori/native setiap kali perangkat audio menolak close.
- Akar masalah: Tidak ada retry/unprepare alternatif setelah driver menolak close.
- Perbaikan: Panggil `waveOutReset` lagi lalu retry `waveOutClose` sekali; jika tetap gagal, catat `LastError` dan lepaskan pin/header hanya setelah `waveOutReset` memastikan driver tidak menulis lagi (atau biarkan OS membersihkan saat proses keluar).
- Efek ke jumlah kode: bertambah (~6 baris)

### [POTENSI-BUG-08] POTENSI-BUG - Batch audio partial tersisa saat unmute
- Lokasi: src/IphoneFluent.Media/AudioOutputPresenter.cs:657-668
- Masalah: Setter `Muted` hanya membersihkan `_batchCount` dan reset player saat `value == true`. Saat kembali `false`, batch partial lama tetap ada dan akan diputar bersama audio baru, menyebabkan click/discontinuity.
- Akar masalah: Pembersihan batch diikat ke keadaan muted, bukan ke perubahan mode.
- Perbaikan: Pindahkan `_batchCount = 0; _player?.Reset();` ke luar `if (value)` agar setiap perubahan mute membersihkan batch.
- Efek ke jumlah kode: berkurang (~2 baris)

### [POTENSI-BUG-09] POTENSI-BUG - Paket RTP duplikat tidak dihitung sebagai drop
- Lokasi: src/IphoneFluent.Media/AudioOutputPresenter.cs:285
- Masalah: `_pending.TryAdd(seq, payload)` mengabaikan nilai balik. Jika seq sudah ada, payload baru dibuang tanpa menambah `DroppedPackets`, sehingga statistik drop tidak akurat dan paket lama tetap menunggu.
- Akar masalah: Return value TryAdd tidak diperiksa.
- Perbaikan: Jika `TryAdd` false, lakukan `DroppedPackets++` dan `continue`.
- Efek ke jumlah kode: berkurang (~2 baris)

### [RESOURCE-07] RESOURCE - Waiter RemoteXPC bocor saat pembatalan
- Lokasi: src/IphoneFluent.AppleProtocol/RemoteXpc/RemoteXpcClient.cs:450-498
- Masalah: Di `ReadRawStreamChunkAsync`, jika `WaitAsync(ct)` dibatalkan, `finally` hanya menghapus waiter bila `!Task.IsCompleted`. Task yang dibatalkan dianggap completed, sehingga waiter tetap ada di `_dataWaiters`. Ini menyebabkan daftar waiter tumbuh dan `WakeWaitersLocked` nanti memanggil `TrySetResult` pada task yang sudah selesai.
- Akar masalah: Kondisi pembersihan memakai `IsCompleted`, bukan keanggotaan daftar.
- Perbaikan: Di `finally`, panggil `waiterList?.Remove(waiterTcs)` tanpa syarat (operasi idempoten).
- Efek ke jumlah kode: tetap (satu baris diubah)

### [RESOURCE-08] RESOURCE - SemaphoreSlim tidak dibuang pada dispose client
- Lokasi: src/IphoneFluent.AppleProtocol/Services/DisplayServiceClient.cs:243-244, src/IphoneFluent.AppleProtocol/Services/PasteboardServiceClient.cs:1084-1085
- Masalah: `Dispose`/`DisposeAsync` hanya meneruskan ke `_xpc`; `_rpcLock` (SemaphoreSlim) tidak pernah dibuang. Pada koneksi yang sering dibuat/putus, ini meninggalkan objek sinkronisasi.
- Akar masalah: Dispose client tidak mencakup field lock internal.
- Perbaikan: Tambahkan `_rpcLock.Dispose()` di kedua metode dispose client (amannya setelah pump berhenti).
- Efek ke jumlah kode: bertambah (~2 baris per file)

### [POTENSI-BUG-10] POTENSI-BUG - PIN kosong/invalid dihitung sebagai percobaan unlock
- Lokasi: src/IphoneFluent.AppleProtocol/Services/HidController.cs:807-811
- Masalah: `_unlockAttemptedThisSession = true` diset sebelum validasi panjang PIN. Jika PIN kosong atau hanya karakter kontrol, fungsi return false tetapi flag tetap true, sehingga auto-unlock tidak akan dicoba lagi pada sesi yang sama.
- Akar masalah: Flag percobaan diset terlalu awal.
- Perbaikan: Pindahkan `_unlockAttemptedThisSession = true` ke setelah `clean.Length > 0` (atau set hanya bila akan mengirim digit).
- Efek ke jumlah kode: tetap (satu baris dipindah)

### [POTENSI-BUG-11] POTENSI-BUG - PIN dimutasi dan dipotong diam-diam
- Lokasi: src/IphoneFluent.AppleProtocol/Services/HidController.cs:810
- Masalah: `clean = new(pin.Where(c => !char.IsControl(c)).Take(32))` menghapus karakter kontrol dan memotong PIN menjadi 32 karakter. Untuk passcode yang memakai simbol/karakter kontrol atau lebih dari 32 karakter, PIN yang dikirim tidak sama dengan yang disimpan.
- Akar masalah: Sanitasi yang tidak sesuai dengan input passcode iOS.
- Perbaikan: Gunakan PIN as-is (maksimal trim spasi di awal/akhir) dan biarkan `TryMapCharToHidUsage` melewati karakter yang tidak didukung; jangan potong sebelum validasi.
- Efek ke jumlah kode: berkurang (~1 baris)

### [TAMBALAN-05] TAMBALAN - Auto-unlock bergantung pada delay tetap dan tap Backspace sintetik
- Lokasi: src/IphoneFluent.AppleProtocol/Services/HidController.cs:808-860
- Masalah: `TryAutoUnlockWithPinAsync` memakai delay tetap (900-1400 ms, 1550-2250 ms, 65 ms, 160 ms, 115-200 ms) dan mengirim tap Backspace sintetik agar tampilan passcode iOS mengikat keyboard. Ini adalah workaround berbasis timing yang rapuh pada perangkat jaringan lambat.
- Akar masalah: Tidak ada sinyal siap dari SpringBoard; diganti dengan penundaan tetap dan keypress dummy.
- Perbaikan: Tunggu sampai layanan keyboard universal terdaftar (sudah ada `_keyboardServiceId`) dan gunakan barrier ping sebelum mengirim digit; hapus tap Backspace sintetik jika layanan keyboard sudah siap.
- Efek ke jumlah kode: berkurang (~8 baris)

### [POTENSI-BUG-12] POTENSI-BUG - Timeout satu RPC meracuni seluruh klien XPC
- Lokasi: src/IphoneFluent.AppleProtocol/RemoteXpc/RemoteXpcClient.cs:258-285
- Masalah: `ReceiveAsync` memanggil `MarkFaulted(TimeoutException)` bila timeout. Karena ReplyChannel tidak berkorelasi, seluruh klien ditandai rusak dan semua panggilan berikutnya gagal sampai reconnect, walau hanya satu RPC yang lambat.
- Akar masalah: Workaround untuk reply yang tidak berkorelasi (tidak ada request id).
- Perbaikan: Batasi poison hanya pada panggilan yang sama; buang reply terlambat yang masuk setelah timeout (drain ReplyChannel) atau tambahkan idempotency key di lapisan atas sebelum memakai kembali klien.
- Efek ke jumlah kode: bertambah (~10 baris)

## 3d. Temuan audit lanjutan (batch file-level)

### [RACE-03] RACE - ListenAsync melepas lock sebelum membaca event
- Lokasi: src/IphoneFluent.AppleProtocol/Usbmux/UsbmuxClient.cs:177-205, 300-318
- Masalah: `ListenAsync` melepas `_rpcLock` setelah handshake awal. Loop pembacaan event `Attached`/`Detached` berjalan tanpa lock, sementara `SendRequestAsync` dapat mengambil lock yang sama dan menulis/membaca frame di socket yang sama. Frame bisa saling menimpa atau terbaca silang.
- Akar masalah: Lock hanya melindungi fase handshake Listen, bukan fase pembacaan event.
- Perbaikan: Serialkan semua akses socket (pegang lock selama seluruh `ListenAsync` dan antrekan RPC), atau pisahkan satu reader task yang meneruskan event lewat channel.
- Efek ke jumlah kode: bertambah (~15 baris) atau ubah model locking

### [POTENSI-BUG-13] POTENSI-BUG - Port RSD yang integer dilewati
- Lokasi: src/IphoneFluent.AppleProtocol/RemoteXpc/RsdHandshake.cs:48-50
- Masalah: `Port` dibaca hanya dengan `pv.AsString()`. Jika RSD mengirim `Port` sebagai integer/uint, `AsString()` null dan service tersebut dilewati meskipun advertised.
- Akar masalah: Asumsi tipe `Port` selalu string.
- Perbaikan: Baca `Port` dari string, lalu fallback `AsUInt64()`/`AsInt64()` dan konversi ke `ushort`.
- Efek ke jumlah kode: tetap (~3 baris)

### [PERFORMA-06] PERFORMA - Count XPC tidak dibatasi dengan aman
- Lokasi: src/IphoneFluent.AppleProtocol/RemoteXpc/XpcObject.cs:328-336, 342-350
- Masalah: `arrCount`/`dictCount` hanya dibatasi `< buf.Length`. Peer dapat mengirim count besar (hingga jutaan) dan memaksa loop `DecodeObject`, yang memakai CPU dan memori besar.
- Akar masalah: Validasi batas atas terlalu longgar.
- Perbaikan: Batasi count dengan nilai masuk akal (misalnya 1<<20) atau tolak jika count melebihi sisa buffer yang masuk akal; pertahankan loop yang ada.
- Efek ke jumlah kode: tetap (~4 baris)

### [RESOURCE-09] RESOURCE - SemaphoreSlim CoreDeviceServiceClient tidak dibuang
- Lokasi: src/IphoneFluent.AppleProtocol/RemoteXpc/CoreDeviceServiceClient.cs:21, 206-207
- Masalah: `_rpcLock` (SemaphoreSlim) tidak dibuang di `Dispose`/`DisposeAsync`. Client yang sering dibuat/putus meninggalkan objek sinkronisasi (sama seperti RESOURCE-08).
- Akar masalah: Dispose hanya meneruskan ke `_xpc`.
- Perbaikan: Tambah `_rpcLock.Dispose()` pada kedua metode dispose (setelah pump berhenti).
- Efek ke jumlah kode: bertambah (2 baris)

## 4. Ringkasan

Jumlah temuan per kategori:
- BUG: 8
- POTENSI-BUG: 14
- RACE: 3
- POTENSI-RACE: 2
- PERFORMA: 6
- RESOURCE: 8
- LOGIC-BERBELIT: 3
- TAMBALAN: 5
- DEAD-CODE: 5
- TEST-NGAWUR: 1

Total: 55 temuan.

Status SPEC:
- TIDAK SESUAI: T1, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15
- SESUAI: T2

Poin SPEC yang ambigu atau konflik dengan kode:
1. T3 "Mute iPhone": kode memisahkan mute ringer iPhone (HID Consumer Mute, manual `ToggleMuteAsync`) dari audio PC (`AudioOutputPresenter.Muted`/volume). Tidak jelas apakah "mute iPhone" berarti ringer iPhone dimute otomatis saat connect atau hanya suara iPhone tidak diputar di speaker (karena audio sudah ke PC).
2. T8 "lock iPhone, unmute iPhone, undim brightness, unforward audio, baru stop": tidak ada tombol/aksi unmute di UI (hanya toggle "Mute / unmute iPhone" di `BtnMuteToggle`) dan tidak jelas apakah "unmute" harus mengirim HID Mute lagi ketika state tidak terlacak setelah reconnect. Kode juga selalu undim di dalam `LockScreenAsync` sebelum lock, sehingga urutan lock→undim tidak mungkin dipenuhi tanpa memisahkan fungsi HID.
3. T15 catatan ambiguous: waktu munculnya overlay (langsung atau setelah 5 detik) tidak ditentukan; kode tidak punya overlay sama sekali, jadi tidak bisa ditentukan dari kode. Perlu keputusan produk sebelum implementasi.
4. T15 "modal reconnect": SPEC tidak menjelaskan isi modal (tombol apa, apakah retry otomatis berlanjut). Kode saat ini menampilkan banner "Connection to iPhone lost" via `ShowBanner`.
5. T7 "minimize ... memicu stop mirror": kode membedakan minimize (pause display stream, sesi/ANCS/notifikasi tetap hidup) dan close (teardown penuh). SPEC tidak menyebut apakah minimize harus lock iPhone dan memutus sesi.
6. T12 "modal muncul hanya pada kondisi ini": kode memunculkan modal reset pada setiap colok USB. TIDAK SESUAI (BUG-02).
7. T9 "Jika mirror tidak aktif saat diklik, perilakunya sesuai spek": SPEC tidak mendefinisikan perilaku yang dimaksud; kode hanya menampilkan window lalu tidak membuka app karena `Controller.IsConnected` false (`MainWindow.xaml.cs:1392-1400`).
8. T1 "kebutuhan app lainnya": tidak dirinci; kode hanya mengecek usbmuxd, HEVC, H264, VC++.
