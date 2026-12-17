# Audit Codebase & Perbaikan — IphoneFluent

- **Tanggal audit:** 2026-12-17 (re-verifikasi terhadap kode saat ini)
- **Branch perbaikan:** `freebuff`
- **Lingkup:** seluruh source di `src/` (App, App.Core, AppleProtocol, Clipboard, Media) dan `tests/`, plus `.sln`, `.csproj`, `.gitignore`, `BUG_TRACKER.md`.
- **Basis bukti:** pembacaan kode dan pencarian statis. Tidak ada pengujian live ke iPhone pada audit ini.
- **Status build setelah perbaikan:** `dotnet build IphoneFluent.sln -c Release -p:Platform=x64` → sukses, 0 warning, 0 error.
- **Status test setelah perbaikan:** `dotnet test IphoneFluent.sln -c Release -p:Platform=x64 --no-build` → **90 passed, 0 failed** (baseline sebelumnya 80 test).

> Catatan verifikasi: dokumen ini sudah dibersihkan dari temuan yang keliru/berlebihan dan kutipan baris sudah disesuaikan dengan kode setelah perbaikan.

---

## Temuan yang Dihapus / Dikoreksi Saat Verifikasi

| ID lama | Keputusan | Alasan |
|---|---|---|
| S6 | **Dihapus** | URL auth Tailscale sudah divalidasi dan membuka AuthURL memang desain yang diharapkan; pencarian `tailscale.exe`/`winget.exe` di PATH adalah perilaku normal. |
| T3 (klaim CBC padding-oracle) | **Dikoreksi** | Klaim padding-oracle CBC terlalu berlebihan. Yang dipertahankan: verifikasi `verify_data` Server `Finished` dan validasi panjang/versi record TLS. |
| T8 | **Dihapus** | Sebagian besar salah: `DisplayServiceClient` memang memicu `StreamFaulted`; loop RTCP hanya menangkap `OperationCanceledException`, dan kegagalan kirim UDP memang best-effort. |
| C8 | **Dihapus** | Terlalu rendah/berlebihan untuk dijadikan temuan; tidak ada bukti crash nyata. |
| Q4 | **Dihapus** | Bukan temuan kode; kebersihan folder `backups/` sudah di-ignore dan tidak memengaruhi build. |

Item yang tetap ada tetapi **ditandai sebagian** setelah perbaikan: **S1, C5, C6, Q1, Q2** (detail di bawah).

---

## Ringkasan Eksekutif

Kualitas rekayasa sudah tinggi: protokol Apple ditulis sendiri dengan test, banyak race sudah dijaga, shutdown berlapis, dan repo bersih. Temuan yang terverifikasi dan sudah ditangani di branch `freebuff`:

1. **Keamanan rantai pasok:** verifikasi Authenticode installer Tailscale (S2), hapus fallback DLL dari CWD (S3), lindungi `AltIrk` dengan DPAPI (S4), karantina vault rusak (S5), dan persempit sumber cache DDI + validasi file (S1, sebagian — manifest hash resmi belum ada).
2. **Transport:** TCP userspace kini punya RTO/retransmisi, reorder buffer, retry SYN, bounded channel; `PumpAsync` menggagalkan socket UDP; TLS-PSK memverifikasi Server `Finished` dan validasi record; kebocoran resource jalur gagal ditutup; parser XPC/plist dibatasi kedalaman; buffer RemoteXPC memakai antrean bergeser (cursor) dan batas ukuran.
3. **Lifecycle, race, I/O UI:** `DisconnectAsync` tidak lagi teardown snapshot di luar lock, pelacak paste sintetis punya TTL, channel HID dibatasi, state clipboard dilindungi lock, field status controller memakai `volatile`/`Interlocked`, single-instance guard aktif, log ditulis asinkron dengan rotasi, preferensi di-debounce, snapshot ANCS ditulis async, `WM_CLIPBOARDUPDATE` diteruskan ke `CallWindowProc`, dan hitungan ukuran gambar memakai `long`.

Tidak ada temuan yang tergolong Critical.

---

## Daftar Temuan Terverifikasi & Status

Severity: **High** = dampak keamanan/keandalan besar; **Medium** = bug nyata atau risiko nyata; **Low** = kebersihan, performa, atau edge case.

### A. Keamanan & Integritas Rantai Pasok

| ID | Sev | Temuan terverifikasi | Bukti (setelah perbaikan) | Status |
|---|---|---|---|---|
| S1 | High | DDI diunduh dari `raw.githubusercontent.com/doronz88/DeveloperDiskImage` tanpa hash/signature resmi; sebelumnya folder `~/.pymobiledevice3` dan `iPhoneLink` juga dipercaya | `src/IphoneFluent.AppleProtocol/Ddi/DdiManager.cs:18, 49-62, 88-100, 146, 171` | **Sebagian.** Kandidat cache dibatasi ke `%LOCALAPPDATA%\IphoneFluent\ddi`; download diserialisasi `SemaphoreSlim`; file `.plist` divalidasi parse sebelum dipindah. **Belum:** manifest SHA-256 resmi (hash Apple/DDI tidak tersedia offline). Risiko integritas unduhan GitHub masih ada. |
| S2 | High | Installer Tailscale diunduh dari URL "latest" lalu dijalankan dengan elevasi tanpa verifikasi tanda tangan | `src/IphoneFluent.App.Core/TailscaleService.cs:312-346, 398-494` | **Selesai untuk MSI.** `VerifyInstallerSignature` memeriksa sertifikat (subject harus mengandung "Tailscale") + `WinVerifyTrust` sebelum `msiexec`. Jalur `winget` tetap tanpa pin versi. |
| S3 | Medium | `zlaac.dll` dicari juga di `Environment.CurrentDirectory` | `src/IphoneFluent.Media/AudioOutputPresenter.cs:118-130` | **Selesai.** Fallback CWD dihapus; hanya `AppContext.BaseDirectory` dan subfoldernya. |
| S4 | Medium | `AltIrk` disimpan base64 plaintext di vault | `src/IphoneFluent.AppleProtocol/Security/DeviceSecretVault.cs:243, 274-278, 326-327` | **Selesai.** Disimpan sebagai `ProtectedAltIrkBase64` (DPAPI); fallback baca `AltIrkBase64` lama untuk migrasi. |
| S5 | Medium | `LoadDevice` tidak menangkap JSON/DPAPI korup | `src/IphoneFluent.AppleProtocol/Security/DeviceSecretVault.cs:52-79` | **Selesai.** Error ditangkap, file dipindah ke `*.corrupt`, mengembalikan `null`. |

### B. Transport, Protokol, dan Tunggu Terkontrol

| ID | Sev | Temuan terverifikasi | Bukti (setelah perbaikan) | Status |
|---|---|---|---|---|
| T1 | High | TCP userspace tanpa retransmisi/RTO, tanpa reorder buffer; SYN hanya sekali; `WriteAsync` bisa menunggu selamanya | `src/IphoneFluent.AppleProtocol/Tunnel/UserspaceIpv6TunnelStack.cs:290-352, 356-390, 440-545, 570-625` | **Selesai.** RTO 250 ms → 4 s, maks 8 retransmisi lalu stream gagal; SYN diulang sampai timeout 8 s; reorder buffer bounded (256 segmen / 4 MB), duplikat dipangkas, FIN ditangani berurutan. **Belum diuji live** dengan packet loss nyata. |
| T2 | Medium | Channel RX TCP/UDP tak terbatas; kegagalan `PumpAsync` tidak memberi tahu UDP | `src/IphoneFluent.AppleProtocol/Tunnel/UserspaceIpv6TunnelStack.cs:15-20, 245-253, 313-320, 510-525` | **Selesai.** UDP bounded 512 (DropOldest), TCP RX bounded 256 dengan backpressure (tidak ACK advance saat penuh); `PumpAsync` memanggil `Fail` ke semua TCP dan UDP. |
| T3 | Medium | TLS-PSK tidak memverifikasi `verify_data` Server `Finished`; record tanpa batas panjang/versi | `src/IphoneFluent.AppleProtocol/Tunnel/TlsPskStream.cs:33, 210-238, 300-312, 370-380` | **Selesai.** `verify_data` dihitung dan dibandingkan constant-time; record > 18432 byte atau major version bukan 0x03/0x02 ditolak. Klaim padding-oracle CBC dihapus. |
| T4 | Medium | Kebocoran resource di jalur gagal (stack/tunnel, `dataTcp`, XPC/stream HID) | `src/IphoneFluent.AppleProtocol/ConnectionOrchestrator.cs:325-365, 596-645`; `src/IphoneFluent.AppleProtocol/Services/HidController.cs:146-185, 1220-1300` | **Selesai.** `stack`, `dataTcp`, `indigoXpc`, `uniXpc`, dan stream fresh di `Reopen*` di-dispose saat gagal. |
| T5 | Low | `NextEphemeralPort` bisa menimpa stream/port aktif setelah wrap | `src/IphoneFluent.AppleProtocol/Tunnel/UserspaceIpv6TunnelStack.cs:83-111, 121-130, 186-202` | **Selesai.** Loop mencari port kosong dan `TryAdd` atomik untuk TCP/UDP. |
| T6 | Low | Parser XPC/plist tanpa batas kedalaman; buffer XPC tanpa batas | `src/IphoneFluent.AppleProtocol/RemoteXpc/XpcObject.cs:274-320`; `src/IphoneFluent.AppleProtocol/Plist/PlistCodec.cs:27, 275, 574`; `src/IphoneFluent.AppleProtocol/RemoteXpc/XpcMessage.cs:23, 63`; `src/IphoneFluent.AppleProtocol/RemoteXpc/RemoteXpcClient.cs:34-35, 362-370, 715-735` | **Selesai.** Kedalaman maks 64 (XPC & plist XML/binary), body XPC maks 64 MB, buffer pesan/recv dan antrean stream dibatasi (16 MB per stream). |
| T7 | Low | `RemoveRange(0, consumed)` berulang di RemoteXPC | `src/IphoneFluent.AppleProtocol/RemoteXpc/RemoteXpcClient.cs:32, 612-630, 798-860` | **Selesai.** Diganti `ByteQueue` dengan cursor/kompaksi amortis untuk `_recvBuffer` dan `_partialXpc`. |

### C. Lifecycle, Race, dan Konsistensi State

| ID | Sev | Temuan terverifikasi | Bukti (setelah perbaikan) | Status |
|---|---|---|---|---|
| C1 | Medium | `DisconnectAsync` timeout 900 ms lalu teardown snapshot di luar lock saat connect masih berjalan | `src/IphoneFluent.App/Services/IphoneControllerService.cs:636-664, 1735, 1850-1885` | **Selesai.** Timeout lock 10 s; jika lock tetap sibuk, teardown snapshot **tidak** dijalankan (hanya log). Connect membatalkan diri sebelum attach dan `AttachLiveServicesLocked` memeriksa cancellation. |
| C2 | Medium | Counter `_pendingSyntheticPasteUps` bisa macet jika task paste gagal/dibatalkan; exception task tidak ditangani | `src/IphoneFluent.App.Core/SyntheticPasteTracker.cs`; `src/IphoneFluent.App/Services/IphoneControllerService.cs:1050-1115` | **Selesai.** Diganti `SyntheticPasteTracker` dengan TTL 5 s; task paste dibungkus try/catch. |
| C3 | Medium | Channel perintah HID tak terbatas | `src/IphoneFluent.App/Services/IphoneControllerService.cs:74-83, 2330-2360` | **Selesai minimal.** Channel dibatasi 256 (`TryWrite` gagal → selesai tanpa antre). Koalesensi move dan pembersihan antrean saat disconnect belum ditambahkan. |
| C4 | Medium | State clipboard diakses tanpa lock dari push loop, keepalive, dan task sync | `src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:57-59, 86-110, 282-296, 618-634, 894-924` | **Selesai.** Semua akses state lewat `_stateLock`; pemrosesan snapshot diserialisasi dengan `_snapshotLock`; keepalive memindahkan panggilan snapshot ke luar `_rpcLock` (mencegah deadlock). |
| C5 | Medium | Timeout swap klien 350 ms; task lama bisa tetap berjalan | `src/IphoneFluent.Clipboard/ClipboardSyncEngine.cs:199` | **Sebagian.** Waktu tunggu `_clientSwapLock` dinaikkan ke 1500 ms dan snapshot diserialisasi. Task lama tetap memakai cancellation token sesi; generation token terpisah belum ditambahkan. |
| C6 | Medium | Field controller dibaca/ditulis lintas thread tanpa sinkronisasi | `src/IphoneFluent.App/Services/IphoneControllerService.cs:110-127, 169-190, 1850-1890` | **Sebagian.** `_phase`, `_statusMessage`, `_progressPercent`, `_currentRotationDegrees`, `_tailscaleStatus` dibuat `volatile`; `_session`/`_hid` diakses lewat `Volatile.Read`/`Interlocked.Exchange` di titik utama. `_displaySession` dan beberapa pembacaan lain masih langsung. |
| C7 | Low | Tidak ada pengaman single-instance | `src/IphoneFluent.App/App.xaml.cs:12, 47-85`; `src/IphoneFluent.App.Core/SingleInstanceGuard.cs` | **Selesai.** Mutex bernama `Local\IphoneFluent.Controller.SingleInstance` + event aktivasi; instance kedua memberi sinyal ke window utama lalu keluar. |

### D. I/O, Performa, dan Responsivitas UI

| ID | Sev | Temuan terverifikasi | Bukti (setelah perbaikan) | Status |
|---|---|---|---|---|
| P1 | Medium | `RaiseLog` menulis `session.log` sinkron di bawah lock, tanpa rotasi | `src/IphoneFluent.App/Services/IphoneControllerService.cs:84-87, 390, 2380-2390, 2466`; `src/IphoneFluent.App.Core/SessionLogWriter.cs` | **Selesai.** `SessionLogWriter` berbasis bounded channel + worker async, rotasi 2 MB dengan 2 backup, `Flush` dan `DisposeAsync`. |
| P2 | Medium | `AppPreferencesStore.Update` menulis file sinkron di setiap perubahan slider; error I/O tidak ditangkap | `src/IphoneFluent.App.Core/AppPreferences.cs:41, 55-70, 86-137`; `src/IphoneFluent.App/Services/IphoneControllerService.cs:680` | **Selesai.** Debounce 250 ms via `Timer`, error simpan ditangkap, `Flush()` dan `Dispose()` dipanggil saat shutdown. |
| P3 | Medium | `AncsNotificationService` menulis seluruh riwayat notifikasi sinkron di UI thread | `src/IphoneFluent.App/Services/AncsNotificationService.cs:101-104, 1987-2045, 2202-2218` | **Selesai.** Snapshot diambil di pemanggil, penulisan di-debounce 150 ms di background, pending snapshot di-flush saat `DisposeAsync`. |
| P4 | Low | `EnsureDdiDownloadedAsync` bisa balapan antar panggilan | `src/IphoneFluent.AppleProtocol/Ddi/DdiManager.cs:25, 93-100` | **Selesai.** `SemaphoreSlim` statis menyerialisasi download. |
| P5 | Low | `width * height * 4` overflow `int` pada validasi `EncodeRgbaToPngAsync` | `src/IphoneFluent.Clipboard/ImageTranscoder.cs:75-82` | **Selesai.** Dihitung dengan `long` + cek batas `int.MaxValue - 54`. |
| P6 | Low | `WindowProcHook` mengembalikan 0 untuk `WM_CLIPBOARDUPDATE` tanpa meneruskan ke `CallWindowProc` | `src/IphoneFluent.App/MainWindow.xaml.cs:66, 1376-1384` | **Selesai.** Pesan diteruskan ke `CallWindowProc` setelah notifikasi controller. |

### E. Test & Kualitas Proyek

| ID | Sev | Temuan terverifikasi | Status |
|---|---|---|---|
| Q1 | Medium | Layer App tidak punya test; test project tidak mereferensikan App | **Sebagian.** Dibuat project `src/IphoneFluent.App.Core` (non-WinUI) berisi `AppPreferences`, `TailscaleService`, `SessionLogWriter`, `SyntheticPasteTracker`, `SingleInstanceGuard`, dengan test baru. Logika besar di `IphoneControllerService`/`MainWindow`/`AncsNotificationService` masih belum bisa di-unit-test langsung. |
| Q2 | Low | Test belum mencakup regresi hardening/transport | **Sebagian.** Ditambah 10 test di `tests/IphoneFluent.Protocol.Tests/AppCoreAndHardeningTests.cs` (debounce preferensi, rotasi log, tracker paste, single-instance, signature installer, proteksi `AltIrk`, karantina vault, overflow gambar, batas kedalaman XPC/plist, penolakan Server `Finished` palsu). Belum ada simulasi loopback packet loss/reorder untuk tunnel TCP. |
| Q3 | Low | `IphoneControllerService` (≈2470 baris) dan `MainWindow.xaml.cs` (≈1450 baris) terlalu besar | Catatan maintainability opsional; tidak dipecah dalam perubahan ini. |

---

## Yang Sudah Baik (Pertahankan)

- Build Release bersih tanpa warning; 90 test lulus (sebelumnya 80); `Nullable` aktif.
- Repo bersih: `.gitignore` mencakup bin/obj/publish/backups dan file rahasia (`*.vault.json`, `*.plist`, `.env`, dll.).
- PIN, private key RemotePairing, dan sekarang `AltIrk` memakai DPAPI CurrentUser dengan entropy.
- Banyak race sudah ditangani: `_transitionLock`, `Interlocked`/`Volatile`, `LoopGuard` SHA-256, idempotensi disposal.
- Teardown shutdown berlapis (window closing, `ProcessExit`, Ctrl handler, `WM_QUERYENDSESSION`) dengan batas waktu.
- Parser protokol (plist, XPC, ANCS, usbmux, mDNS) punya pengecekan batas dan test.
- Kegagalan loop receive `DisplayServiceClient` memang memicu `StreamFaulted` (klaim T8 dicabut).

---

## Sisa Pekerjaan / Catatan

1. **S1:** Sediakan manifest SHA-256 resmi untuk DDI (pin versi/commit + hash per file) dan verifikasi sebelum mount serta saat menemukan cache.
2. **S2:** Pertimbangkan pin versi `winget` atau lewati winget bila verifikasi Authenticode tidak dapat dipastikan.
3. **C3/C5/C6:** Koalesensi event move HID, generation token untuk task clipboard lama, dan audit sisa akses `_displaySession` lintas thread.
4. **Q1/Q2:** Tambah test untuk `IphoneControllerService` (setelah ekstraksi coordinator) dan loopback test `UserspaceIpv6TunnelStack` dengan loss/reorder/duplikasi.
5. **Uji manual dengan iPhone (tidak bisa dilakukan di audit ini):** USB → Wi-Fi → mirror/audio; clipboard dua arah & Ctrl+V; disconnect saat connect berjalan; close app saat sesi aktif; jaringan buruk tidak membuat layar macet permanen.
