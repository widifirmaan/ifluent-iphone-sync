# SPEC iFluent (sumber kebenaran, absolut)

Untuk SETIAP task: temukan file dan fungsi yang mengimplementasikannya, verifikasi perilakunya, cari bug, race, resource leak, tambalan, dan logic berbelit, lalu pastikan ada test yang menguji perilaku tersebut.

## T1. Requirement check saat app dibuka
Aturan: cek usbmuxd, HEVC, H264, VC++, dan kebutuhan app lainnya. Jika ada yang belum terinstall, tampilkan prompt untuk install semuanya beserta progress.
Cek:
- Semua dependency dicek, tidak ada yang terlewat
- Prompt install mencakup semua yang kurang sekaligus, dengan progress
- Tidak ada pengecekan yang diulang tanpa perlu

## T2. Pairing via USB
Aturan: saat iPhone dicolok, minta pairing (kebutuhan remote WiFi), pair Bluetooth untuk notifikasi, setup PIN. Setelah semua selesai, tampilkan modal agar user mencabut USB. Saat USB dicabut, langsung coba connect mirror control.
Cek:
- Urutan langkah pairing benar dan tiap langkah ditunggu selesai (tidak ada race antar langkah)
- Modal cabut USB hanya muncul setelah SEMUA langkah selesai
- Connect otomatis terpicu tepat saat USB dicabut, tanpa polling berlebihan

## T3. Koneksi mirror WiFi
Aturan: coba local network dulu, jika gagal coba Tailscale (jika sudah setup di PC). Lalu unlock PIN jika iPhone di lockscreen. Mute iPhone dan forward audio ke PC.
Cek:
- Urutan fallback local, lalu Tailscale, benar dan sederhana
- Unlock PIN hanya jika memang terkunci
- Mute dan forward audio sesuai spek. Cari tambalan audio (mute/unmute berulang untuk mengakali bug) dan hapus, perbaiki akar masalahnya

## T4. Input native
Aturan: scroll, tap, long press bersih dan native, tanpa emulasi.
Cek:
- Tidak ada emulasi, simulasi, atau konversi event yang berbelit
- Jalur input sependek mungkin, tanpa delay atau sleep buatan

## T5. Clipboard sync
Aturan: sync dua arah untuk file, image, dan text. Selalu aktif selama app berjalan.
Cek:
- Dua arah benar untuk ketiga tipe
- Tidak ada loop sync (A ke B ke A tanpa henti)
- Race antara perubahan clipboard di dua sisi
- Listener dan resource dibersihkan, tidak bocor
- Tetap aktif di semua state (mirror aktif, di tray)

## T6. File yang tidak didukung protokol clipboard
Aturan: zip file yang dicopy dari Windows.
Cek:
- Zip hanya untuk file yang memang tidak didukung
- File temp zip dibersihkan, tidak menumpuk
- Tidak membaca seluruh file ke memori jika bisa di-stream

## T7. Minimize, close, dan buka ulang
Aturan: minimize dan close memindahkan app ke tray dan menjalankan prosedur stop mirror. Saat dibuka ulang (dari tray atau exe), mirror terbuka lagi dan iPhone di-unlock PIN jika terkunci.
Cek:
- Minimize dan close sama-sama ke tray dan memicu stop mirror
- Buka dari tray dan buka dari exe (instance kedua) sama-sama memulihkan mirror
- Tidak ada instance ganda, tidak ada state sisa

## T8. Prosedur stop mirror
Aturan, urutan persis: lock iPhone, unmute iPhone, undim brightness, unforward audio, baru stop.
Cek:
- Urutan persis seperti di atas, tiap langkah ditunggu selesai
- Jika satu langkah gagal, langkah berikutnya tetap dijalankan dan stop tetap tuntas
- Hanya ada SATU implementasi prosedur ini dan dipakai semua jalur (tray, close, error)

## T9. Notifikasi Bluetooth
Aturan: notifikasi lewat Bluetooth, diforward ke Windows notification. Klik Windows notification atau item di history, lalu pindah ke mirror dan buka aplikasi terkait.
Cek:
- Forward ke Windows benar untuk semua notifikasi
- Klik dari toast dan dari history sama-sama berfungsi dan membuka app yang benar
- Jika mirror tidak aktif saat diklik, perilakunya sesuai spek

## T10. Notifikasi dan clipboard terus aktif
Aturan: keduanya terus aktif.
Cek:
- Tidak ikut berhenti saat stop mirror atau di tray
- Koneksi Bluetooth dan listener tidak bocor atau mati diam-diam

## T11. Soft keyboard iPhone
Aturan: nonaktif selama mirroring aktif.
Cek:
- Dinonaktifkan saat mirror mulai
- Dikembalikan saat mirror berhenti, termasuk saat stop tidak normal (crash, putus)

## T12. USB dicolok saat sudah ada iPhone terpair
Aturan: tampilkan modal. Yes: reset dan pairing ulang sesuai T2, termasuk hapus dan pair ulang Bluetooth dengan iPhone yang tercolok. No: tidak melakukan apa-apa.
Cek:
- Modal muncul hanya pada kondisi ini
- Yes: reset benar-benar bersih (pairing lama dan Bluetooth lama terhapus) sebelum pairing ulang
- No: tidak ada efek samping sama sekali

## T13. IP
Aturan: IP local dinamis. IP Tailscale mengikuti yang dipilih di settings.
Cek:
- IP local tidak di-hardcode atau di-cache basi
- IP Tailscale benar-benar dibaca dari settings

## T14. iPhone dilock dari iPhone
Aturan: feedback sampai ke PC, muncul alert, tombol lock berubah menjadi unlock, tombol lain di bawah layar dinonaktifkan.
Cek:
- Deteksi lock dari sisi iPhone sampai ke UI
- Tombol kembali normal saat di-unlock (dari PC maupun dari iPhone)
- State tombol selalu konsisten dengan state lock sebenarnya

## T15. Koneksi putus saat mirror
Aturan: layar freeze, koneksi terus dicoba. Overlay teks kecil di tengah atas layar: "slow bandwidth, retrying". Jika 30 detik masih gagal, tampilkan modal reconnect.
Cek:
- Freeze 5 detik, retry terus berjalan, overlay muncul sesuai spek
- Timer 30 detik dihitung dari awal putus, dan dibatalkan jika koneksi pulih
- Overlay hilang saat pulih. Tidak ada retry ganda atau timer bocor
- Modal reconnect tidak muncul dua kali
- Catatan ambigu: kapan overlay muncul (langsung atau setelah 5 detik). Jika kode tidak jelas, laporkan, jangan menebak.