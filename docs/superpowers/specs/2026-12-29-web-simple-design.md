# Desain Web 2 (branch `web-simple`)

Status: disetujui. Tanggal: 2026-12-29.

## 1. Tujuan dan alasan

Manajemen ingin menguji dua versi traceability berjalan bersamaan:

- **Web 1** (`main`): scan per pos. Hardware-nya belum siap semua.
- **Web 2** (`web-simple`): alur scan lama seperti commit `1ed7b78`, yang hardware-nya sudah siap, ditambah Generate ID dan cetak versi terbaru.

Salah satunya mungkin dikembangkan lebih jauh, jadi keduanya dipisah penuh: branch, database, port, dan deploy.

**Berhasil jika:** satu WO di Web 2 bisa berjalan dari pembuatan label sampai Packing Outer, sementara Web 1 tetap berjalan dan datanya tidak berubah.

**Bukan bagian pekerjaan ini:** sinkronisasi data antar-web, laporan gabungan, login bersama, pemindahan data Web 1 ke Web 2.

**Tidak boleh terjadi:** perubahan apa pun pada `main`, database, folder server, atau container Web 1.

## 2. Pendekatan

| Pilihan | Hasil pertimbangan |
|---|---|
| Satu branch dengan pengaturan mode | Ditolak user: salah satu web bisa dikembangkan sendiri |
| Branch dari `1ed7b78`, fitur baru dipindahkan | Perbaikan cetak harus dipindahkan manual dan rawan tertinggal |
| **Branch dari `main` (`cf97ab8`), alur scan lama dikembalikan** | **Dipakai.** Generate ID dan cetak ikut utuh; perbaikan cetak mudah disalin antar-branch |

## 3. Alur dan menu

Menu Web 2: Control Room, Scan NG, Rework Selesai, OK Akhir, Generate ID, Packing Inner, Packing Outer, Riwayat Unit, Laporan Harian, Super Admin Studio.

Menu station ST-01 s/d ST-08, Final Station Inspection, dan Pos Repair dihapus, termasuk endpoint `station-ok`.

```
Unit bagus : scan serial di OK Akhir ------------------------> Packing Inner -> Packing Outer
Unit NG    : Scan NG (tempel stiker NG, pilih pos & defect)
             -> Rework Selesai -> OK Akhir (scan stiker NG + serial) -> Packing Inner -> ...
```

Aturan mengikuti `1ed7b78`:

- OK Akhir punya dua mode: serial saja, dan stiker NG + serial untuk unit hasil rework.
- Mode serial menolak stiker NG. Mode rework menolak unit yang belum selesai rework.
- Stiker NG dipakai urut dari nomor terkecil. Serial OK Akhir urut tanpa lompat sesuai WO.
- Batas rework tetap `TRACE_NG_MAX_ATTEMPTS` (3), setelah itu Tahan QC.
- ST-09 aktif lagi sebagai pilihan pos asal defect di Scan NG.

Yang tetap mengikuti versi terbaru, karena menyatu dengan generate per WO:

- Sesi produksi dipakai bersama per Line, dimulai oleh akun dengan hak `production.manage`.
- WO memiliki tanggal produksi, batch, dan serial PLN otomatis. Target tidak harus kelipatan isi inner.
- Hak Scan NG (`ng.record`) dan Rework (`repair.record`) terpisah.

**Disetujui:** di `1ed7b78`, unit hasil rework wajib masuk ke WO lain (`WO_SAME`). Di versi terbaru boleh kembali ke WO asal. Web 2 memperbolehkan WO asal.

## 4. Label dan penomoran

> **Diganti 2026-12-30:** batch mengikuti Panduan Nomer Serial R01, yaitu huruf bulan + tanggal (mis. `M30`), untuk serial PLN dan stiker box. Format stiker box sekarang `INNER:1P:26M30:0001`. Aturan B51 di bawah tidak berlaku lagi, tetapi stiker lamanya tetap bisa di-scan. Pengaturan brand, teks UI, format kode, printer, dan export dihapus dari Super Admin.

| Label | Dibuat | Isi QR | Tulisan pada stiker |
|---|---|---|---|
| NG | Manual dari menu Generate ID | `NG:000001` | `NG:000001` |
| Inner | Otomatis saat WO dibuat, bisa juga manual | `INNER:1P:261229:B51:0001` | seperti sekarang |
| Outer | Otomatis saat WO dibuat, bisa juga manual | `OUTER:1P:261229:B51:0001` | seperti sekarang |

- Web 2 tidak membuat label `INT`. Tab "ID Internal" menjadi "Label NG", dan scan `INT:` ditolak dengan pesan bahwa stiker itu milik Web 1.
- Label NG memakai nomor urut biasa tanpa tanggal/batch, agar tulisan "NG" selalu terlihat di stiker.
- Nomor kembar dengan Web 1 dicegah begini:
  - NG dan INT sudah berbeda awalan.
  - Batch Web 2 mulai dari **B51**. Saran batch dimulai dari B51, dan B01 s/d B50 ditolak.
  - Label Inner/Outer manual tanpa batch mulai dari nomor **500001**.
- Serial PLN **tidak** bisa dicek ke Web 1. Jika SKU dan tanggalnya sama tetapi produknya berbeda, nomor awal WO harus diatur berbeda oleh leader. Form WO menampilkan pengingat ini.

## 5. Database

Database PostgreSQL baru dan kosong. Migrasi 0001 s/d 0012 dipakai apa adanya. Perubahan khusus Web 2 ada di `0100_web_simple.sql`: mengaktifkan ST-09 dan memulai nomor Inner/Outer dari 500001.

Migrasi Web 2 berikutnya memakai nomor 0101 ke atas supaya tidak bentrok dengan migrasi `main`.

## 6. Server dan deploy

| | Web 1 | Web 2 |
|---|---|---|
| Folder | `/opt/traceability-mcb` | `/opt/traceability-mcb-simple` |
| Nama Compose | `lelco-traceability` | `lelco-traceability-simple` |
| Port | tidak berubah | `TRACE_PUBLIC_PORT`, usulan 8186 |
| Deploy | push ke `main` | push ke `web-simple` |

- Nama Compose berbeda membuat container, jaringan, dan volume otomatis terpisah.
- Workflow di `web-simple` hanya dipicu oleh branch itu dan hanya menyentuh folder Web 2. Jika folder atau `.env` belum disiapkan, langkah deploy dilewati dengan pesan.
- Cookie Web 2 bernama `trace_simple_session`, `trace_simple_operator`, dan `trace_simple_admin`, karena browser tidak membedakan cookie berdasarkan port.
- Judul web, halaman login, dan header menampilkan penanda "Web 2" agar operator tidak salah web.

Persiapan sekali di server: clone branch ke folder baru, lalu isi `.env` dengan port, password database, kunci internal, dan email admin sendiri.

## 7. Cetak Argox

Template, ukuran, kalibrasi, dan posisi QR tidak berubah.

Aplikasi Auto-Print sekarang hanya mengenal satu alamat web dan membaca jenis gulungan saat tersambung saja. Jika dua aplikasi berjalan di satu printer, penggantian gulungan di satu aplikasi tidak diketahui aplikasi lainnya, sehingga label bisa tercetak di gulungan yang salah.

Karena itu, aplikasi versi `web-simple` mendukung **dua koneksi dalam satu aplikasi**: Web 1 dan Web 2, masing-masing dengan alamat dan akun sendiri, tetapi memakai satu printer dan satu status gulungan. PC printer cukup menjalankan aplikasi ini sebagai pengganti yang lama. Koneksi yang dikosongkan diabaikan. API Web 1 tidak berubah.

Tombol gulungan 20×10 mm bertuliskan "INT / NG".

## 8. Pemeriksaan

- `dotnet build` tanpa error. Lint, typecheck, dan build web lewat CI, karena PC ini tidak memiliki Node.
- Uji API pada database kosong: buat WO, pastikan hanya Inner/Outer yang dibuat dan batch-nya B51; generate NG; jalankan alur unit bagus dan unit NG sampai Packing Outer.
- Uji penolakan: scan `INT:`, batch B01, stiker NG tidak urut, OK Akhir sebelum rework selesai.
- Login Web 1 dan Web 2 bersamaan di satu browser.
- Cetak fisik NG, Inner, dan Outer di Argox dilakukan oleh user.
- `git diff cf97ab8 origin/main` tetap kosong dari sisi pekerjaan ini.

## 9. Keputusan yang diserahkan ke pelaksana

Susunan kode pengembalian alur lama, tampilan penanda "Web 2", dan tata letak dua koneksi pada aplikasi cetak.
