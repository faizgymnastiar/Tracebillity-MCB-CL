# Web 2 (branch `web-simple`): pemasangan di server

Web 2 berjalan di samping Web 1 pada server yang sama. Container, basis data, volume, dan port-nya terpisah.

| | Web 1 | Web 2 |
|---|---|---|
| Branch | `main` | `web-simple` |
| Folder server | `/opt/traceability-mcb` | `/opt/traceability-mcb-simple` |
| Nama project Docker | `lelco-traceability` | `lelco-traceability-simple` |
| Port | sesuai `.env` Web 1 | 8186 |
| Batch stiker box | `B01`, `B02`, ... | batch PLN: huruf bulan + tanggal, mis. `M30` |

## Sekali saja: siapkan folder di server

Lakukan setelah branch `web-simple` ada di GitHub.

1. Pastikan port 8186 kosong. Perintah ini tidak boleh menampilkan baris LISTEN:

   ```bash
   sudo ss -ltn 'sport = :8186'
   ```

2. Clone branch. Jalankan sebagai user yang menjalankan GitHub runner, supaya deploy otomatis boleh menulis ke folder ini:

   ```bash
   sudo mkdir -p /opt/traceability-mcb-simple
   sudo chown "$USER" /opt/traceability-mcb-simple
   git clone -b web-simple https://github.com/faizgymnastiar/Tracebillity-MCB-CL.git /opt/traceability-mcb-simple
   cd /opt/traceability-mcb-simple/deployment
   cp .env.example .env
   ```

3. Isi `.env`. Jangan menyalin `.env` Web 1.
   - `TRACE_PUBLIC_PORT=8186`
   - `TRACE_POSTGRES_PASSWORD`: password baru, hanya huruf dan angka (misalnya hasil `openssl rand -hex 24`).
   - `TRACE_INTERNAL_API_KEY`: kunci baru (`openssl rand -hex 32`).
   - `TRACE_BOOTSTRAP_EMAIL` dan `TRACE_BOOTSTRAP_PASSWORD`: admin pertama Web 2.

4. Jalankan dan periksa:

   ```bash
   docker compose up -d --build
   curl -f http://127.0.0.1:8186/healthz
   ```

5. Buka `http://<alamat-server>:8186`. Judul tab diawali `[Web 2]`. Master data dan akun diisi dari awal karena basis datanya baru.

Sesudah itu, setiap push ke `web-simple` memperbarui Web 2 secara otomatis. Selama `.env` belum ada, langkah deploy dilewati dengan peringatan.

## Aplikasi cetak Argox

Satu aplikasi melayani dua web dengan satu printer. Di PC printer:

1. Salin seluruh folder `deployment/windows` dari branch `web-simple` menggantikan yang lama. Pengaturan Web 1 dan posisi tiap gulungan tersimpan di luar folder itu, jadi tidak hilang.
2. Buka `Mulai-Argox-AutoPrint.cmd`, lalu isi baris Web 2 (URL, email, password). Baris yang email atau password-nya kosong diabaikan.
3. Tutup aplikasi versi lama. Jangan menjalankan dua aplikasi untuk printer yang sama.

Gulungan 20x10 mm dipakai bersama: `INT` untuk Web 1 dan `NG` untuk Web 2.

## Aturan selama uji paralel

- Serial PLN tidak dapat dicek silang karena basis datanya terpisah, dan Web 2 otomatis mulai dari 0001. Untuk material dan tanggal yang sama, isi Nomor Urut Awal yang berbeda di salah satu web.
- Satu WO dikerjakan di satu web saja. Label dari Web 1 tidak dikenal di Web 2, begitu juga sebaliknya.

## Mematikan Web 2

```bash
cd /opt/traceability-mcb-simple/deployment
docker compose stop
```

Data tetap tersimpan. Jangan memakai `docker compose down -v`, karena itu menghapus basis data Web 2.
