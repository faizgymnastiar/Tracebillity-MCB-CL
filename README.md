# LELCO Traceability MCB CL

Sistem traceability produksi MCB CL (Plant Jatake) dengan **frontend Next.js** dan **backend .NET 8**
yang dipisah tegas. Mockup HTML asli disimpan di `reference/mockup/` sebagai acuan SSOT visual.

## Struktur repositori

```
.
├── .github/workflows/deploy.yml      CI: build .NET + Next.js, publish image, deploy opsional
├── deployment/
│   ├── compose.yaml                  postgres + trace-api + trace-web + nginx (satu port publik)
│   ├── compose.dev.yaml              Mode dev hot reload (postgres + dotnet watch + next dev)
│   ├── .env.example                  variable fondasi (DB, enforcement, admin awal)
│   └── nginx-industrial.conf         Reverse proxy on-prem
├── docs/traceability/                Dokumen per fase + catatan implementasi serah terima
├── reference/mockup/                 Mockup HTML/JS/CSS asli (read-only acuan)
├── trace-api/                        Backend .NET 8 (layered)
│   ├── src/Traceability.Domain/      Entity, aturan barcode, format kode, jam WIB, katalog hak
│   ├── src/Traceability.Application/ Kontrak DTO + interface service
│   ├── src/Traceability.Infrastructure/
│   │   ├── Foundation/               TraceDb (PostgreSQL), migrasi, akun/login, master, sesi produksi
│   │   └── Migrations/*.sql          Skrip SQL terversi (embedded, idempoten)
│   ├── src/Traceability.Api/         Controller HTTP di /api/v1 + penegakan izin
│   ├── Dockerfile
│   └── Traceability.sln
├── trace-web/                        Frontend Next.js 16 (App Router)
│   ├── src/app/                      Halaman + route handler /api/v1 (proxy tipis)
│   ├── src/components/               Workspace scan, label, produksi, database, laporan, super admin
│   ├── src/server/trace-backend.ts   Klien server-side ke trace-api (token + versi konteks)
│   ├── src/server/session.ts         Cookie token sesi + pemetaan hak ke menu UI
│   └── Dockerfile
├── .gitignore
└── README.md
```

## Pembagian tanggung jawab

| Aspek | trace-web (Next.js) | trace-api (.NET 8) |
| --- | --- | --- |
| UI & routing halaman | Ya | Tidak |
| Menyimpan token sesi di cookie `httpOnly` | Ya | Tidak |
| Verifikasi login, hak operasi, masa berlaku sesi | Tidak | Ya |
| Kontrak `/api/v1/**` untuk browser | Proxy tipis | Pemilik data & aturan |
| Scan OK/NG/rework, inner/outer box | - | Ya |
| Rekap harian, database trace, export CSV | - | Ya |
| Akun, hak, master produksi, sesi produksi + WO | Meneruskan | Menyimpan (PostgreSQL) |
| Stok label QR NG, batch, job cetak, sequence penerbitan | Meneruskan | Menyimpan (PostgreSQL) + ledger berkas |
| Konfigurasi brand/kode/printer | Meneruskan | Menyimpan |

Login memakai **email + password** terhadap backend. Cookie `trace_session` (httpOnly) berisi token
opaque yang dikirim ke API sebagai `x-trace-session`; identitas pelaku, hak, dan konteks produksi
selalu diambil backend dari token tersebut, bukan dari input browser.

Header konteks lama masih dikenali **hanya** saat `Trace:Auth:Enforced=false` (mode demo):

```
X-Trace-Operator, X-Trace-Work-Order, X-Trace-Material-Lot, X-Trace-Line,
X-Trace-Shift, X-Trace-Sku, X-Trace-Destination, X-Trace-Admin: granted
```

Transaksi scan juga mengirim `x-trace-context-version` (versi konteks yang sedang tampil di layar).
Bila WO aktif di sesi berubah, versi naik dan backend membalas `409 CONTEXT_STALE` sampai layar
dimuat ulang — hasil scan tidak mungkin masuk ke WO yang salah.

`X-Trace-Internal-Key` opsional; bila `Trace:InternalApiKey` diisi, API menolak request tanpa kunci
(kecuali `/api/v1/health`).

## Menjalankan lokal

Basis data aplikasi adalah **PostgreSQL 17**. Semua cara di bawah menjalankan PostgreSQL di
container Docker, jadi Anda **tidak perlu memasang PostgreSQL** di komputer. Tabel dibuat otomatis
oleh migrasi saat API start. Prasyarat minimal: Git dan Docker Desktop (Windows/macOS) atau Docker
Engine + Compose v2 (Linux).

Pilih salah satu:

| Cara | Untuk | URL |
| --- | --- | --- |
| [A. Docker lengkap](#a-docker-lengkap-seperti-produksi) | Mencoba/memakai aplikasi, uji LAN | http://127.0.0.1:8080 |
| [B. Docker dev + hot reload](#b-docker-dev-dengan-hot-reload) | Mengubah kode tanpa pasang .NET/Node | http://127.0.0.1:8000 |
| [C. Manual](#c-manual-dotnet-run--npm-run-dev) | Debug di IDE | http://127.0.0.1:3001 |

### A. Docker lengkap (seperti produksi)

Jalankan dari **root repo** di PowerShell. Langkahnya sama di bash, kecuali cara membuat password.

**1. Buat file konfigurasi**

```powershell
git clone https://github.com/faizgymnastiar/Tracebillity-MCB-CL.git
cd Tracebillity-MCB-CL
copy deployment\.env.example deployment\.env
```

**2. Isi `deployment/.env`** (buka di editor). Minimal:

| Variabel | Isi |
| --- | --- |
| `TRACE_POSTGRES_PASSWORD` | Password database, wajib. Huruf dan angka saja, minimal 24 karakter. **Jangan diubah** setelah start pertama karena password ikut tersimpan di volume database. |
| `TRACE_INTERNAL_API_KEY` | String acak panjang (huruf dan angka). |
| `TRACE_BOOTSTRAP_EMAIL` | Email admin pertama. |
| `TRACE_BOOTSTRAP_PASSWORD` | Opsional. Bila kosong, password sementara dicetak sekali di log API. |
| `TRACE_NG_SERIAL_PATTERN` | Regex serial produk yang diterima saat scan OK akhir. |

Membuat string acak di PowerShell (jalankan dua kali, satu untuk tiap variabel):

```powershell
-join ((48..57) + (65..90) + (97..122) | Get-Random -Count 40 | ForEach-Object {[char]$_})
```

Di Linux/macOS: `openssl rand -hex 32`.

**3. Build dan jalankan**

```powershell
docker compose -f deployment/compose.yaml up -d --build
docker compose -f deployment/compose.yaml ps
curl.exe -f http://127.0.0.1:8080/healthz
```

Compose otomatis membaca `deployment/.env` karena berada di folder yang sama dengan
`compose.yaml`. Kalau `.env` Anda di root repo, tambahkan `--env-file .env` setelah
`docker compose`. Perintah `docker compose up` tanpa `-f` dari root repo akan gagal dengan pesan
`no configuration file provided`.

Service `postgres` harus berstatus `healthy`. Build pertama butuh beberapa menit.

**4. Login pertama**

Buka http://127.0.0.1:8080 dan login dengan `TRACE_BOOTSTRAP_EMAIL`. Bila password bootstrap
dikosongkan, ambil password sementara dari log, lalu ganti saat diminta:

```powershell
docker compose -f deployment/compose.yaml logs trace-api | Select-String password
```

Admin awal hanya dibuat saat tabel akun kosong. Kalau log berisi `Provisioning admin dilewati`,
isi `TRACE_BOOTSTRAP_EMAIL` lalu jalankan `docker compose -f deployment/compose.yaml up -d` lagi.

**Perintah harian**

```powershell
docker compose -f deployment/compose.yaml stop                    # hentikan, data tetap
docker compose -f deployment/compose.yaml up -d                   # nyalakan lagi
docker compose -f deployment/compose.yaml up -d --build           # setelah git pull
docker compose -f deployment/compose.yaml logs --tail=100 postgres trace-api
docker compose -f deployment/compose.yaml exec postgres psql -U traceability -d traceability   # konsol SQL
```

Jangan menjalankan `docker compose down -v`. Perintah itu menghapus volume `trace-postgres`
beserta seluruh data.

Untuk membuka aplikasi dari PC lain di LAN atau memasang di server, lihat
[docs/traceability/Deployment-LAN.md](docs/traceability/Deployment-LAN.md).

### B. Docker dev dengan hot reload

```powershell
docker compose -f deployment/compose.dev.yaml up -d
```

Buka http://127.0.0.1:8000. Build image aplikasi tidak diperlukan. Next.js memakai Fast Refresh
dan API memakai `dotnet watch`. PostgreSQL dev berjalan di volume `dev-postgres` dengan password
`devpass` (ubah lewat `TRACE_DEV_POSTGRES_PASSWORD`). Port dibuka di `127.0.0.1:15432`, sehingga
bisa dibuka dari pgAdmin/DBeaver (database dan user: `traceability`).

Login pertama memakai `dev-admin@example.test`. Password sementara ada di log API pada startup
pertama (`docker compose -f deployment/compose.dev.yaml logs trace-api`). Ganti setelah login. Untuk
uji scan OK di dev, gunakan serial contoh `DEV-SN-001`.

Jika `package-lock.json` berubah, restart layanan web agar `npm ci` dijalankan ulang. Untuk
menghentikan: `docker compose -f deployment/compose.dev.yaml stop`.

### C. Manual (`dotnet run` + `npm run dev`)

Prasyarat: .NET SDK 8, Node.js 22+, npm, Docker (untuk PostgreSQL).

```powershell
# Sekali saja — PostgreSQL lokal di port 5432
docker run -d --name trace-pg -e POSTGRES_DB=traceability -e POSTGRES_USER=traceability `
  -e POSTGRES_PASSWORD=devpass -p 127.0.0.1:5432:5432 -v trace-pg-dev:/var/lib/postgresql/data postgres:17

# Terminal 1 — backend (http://127.0.0.1:5080)
$env:Trace__Db__ConnectionString = 'Host=localhost;Database=traceability;Username=traceability;Password=devpass'
$env:Trace__BootstrapAdmin__Email = 'admin@example.test'
dotnet run --project trace-api/src/Traceability.Api/Traceability.Api.csproj

# Terminal 2 — frontend (http://127.0.0.1:3001)
cd trace-web
npm install
npm run dev
```

Bila port 5432 sudah dipakai PostgreSQL lain, ganti menjadi `-p 127.0.0.1:5433:5432` dan
`Port=5433` di connection string. Hari berikutnya cukup `docker start trace-pg`.

### Pindah dari versi SQLite lama

Versi sebelumnya menyimpan data di berkas SQLite pada volume `trace-data`. Data itu **tidak**
pindah otomatis: PostgreSQL mulai kosong. Untuk membawa akun, master, label, dan transaksi lama,
jalankan langkah di bawah dari root repo. Jalankan **sebelum** operator mulai memakai versi
PostgreSQL, karena import menolak database yang sudah berisi transaksi.

```powershell
$dc = @('-f', 'deployment/compose.yaml')   # tambah '--env-file', '.env' bila .env di root

# 1. Salin SQLite + ledger lama dari volume ke folder backup
$backup = Join-Path (Get-Location) ('trace-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $backup | Out-Null
docker compose @dc stop
docker run --rm -v lelco-traceability_trace-data:/src -v "${backup}:/dst" alpine sh -c "mkdir -p /dst/data && cp -a /src/. /dst/data/"
docker run --rm -v lelco-traceability_trace-label-ledger:/src -v "${backup}:/dst" alpine sh -c "mkdir -p /dst/ledger && cp -a /src/. /dst/ledger/"

# 2. Siapkan PostgreSQL dan image API
docker compose @dc up -d --wait postgres
docker compose @dc build trace-api

# 3. Import dari SALINAN (SQLite perlu folder yang bisa ditulis; jangan mount :ro)
$import = Join-Path $backup 'import'
New-Item -ItemType Directory -Path $import | Out-Null
Copy-Item "$backup\data\traceability.db*" $import
docker compose @dc run --rm --no-deps -v "${import}:/import" trace-api --import-sqlite /import/traceability.db

# 4. Kembalikan ledger label, lalu nyalakan semua
docker compose @dc create trace-api
$api = docker compose @dc ps -aq trace-api
docker cp "${backup}\ledger\." "${api}:/var/lib/trace-labels/"
docker compose @dc up -d
```

Langkah 3 harus mencetak `Import <tabel>: N baris` untuk setiap tabel. Setelah itu, login memakai
akun dan password lama. Kalau import gagal, PostgreSQL tetap kosong (import memakai satu
transaksi). Perbaiki penyebabnya lalu ulangi langkah 3. Biarkan volume `trace-data` dan folder
backup sampai data di PostgreSQL sudah diverifikasi.

Gejala umum:

- **Login akun lama gagal**: import belum berjalan atau gagal. Cek dengan
  `docker compose @dc exec postgres psql -U traceability -d traceability -c "select email from accounts;"`.
- **`SQLite Error 14: unable to open database file`**: folder import di-mount read-only, atau
  path salah. Gunakan salinan seperti langkah 3.
- **`Import memerlukan target baru`**: PostgreSQL sudah berisi data. Untuk mengulang dari nol (data
  PostgreSQL hilang): `docker compose @dc down`, `docker volume rm lelco-traceability_trace-postgres`,
  lalu ulangi dari langkah 2.
- **API berhenti dengan `password authentication failed`**: `TRACE_POSTGRES_PASSWORD` berbeda dari
  password saat volume `trace-postgres` dibuat.

### Catatan admin awal

Untuk mengatur akses, buka **Super Admin Studio → Akun & izin** dengan akun yang mempunyai izin
kelola akun. Pilih **Preset role** saat membuat atau mengubah akun, lalu sesuaikan izin tambahan bila
diperlukan. Beranda dan navigasi mengikuti izin tersimpan. Perubahan berlaku saat halaman dimuat
ulang.

Saat start pertama, backend menjalankan migrasi terversi dan mengisi **admin awal** karena tabel
akun masih kosong:

- Set `Trace__BootstrapAdmin__Email` (wajib) sebelum start pertama — tanpa email, provisioning
  dilewati dan tidak ada akun yang bisa login (dilihat di log API).
- `Trace__BootstrapAdmin__Password` boleh diisi; bila kosong, backend men-generate password
  sementara yang dicetak SEKALI di log dan wajib diganti pada login pertama (layar login memaksa).

Tidak ada password bawaan yang dikodekan di sumber maupun basis data. Password disimpan sebagai
hash oleh framework (`IPasswordHasher` / PBKDF2 Identity).

`trace-web/.env.local` (opsional):

```
TRACE_API_ORIGIN=http://127.0.0.1:5080
TRACE_API_INTERNAL_KEY=
```

Skrip frontend: `npm run dev`, `npm run build`, `npm run start`, `npm run lint`, `npm run typecheck`.

## Endpoint backend (`trace-api`, prefix `/api/v1`)

| Method | Path | Keterangan |
| --- | --- | --- |
| GET | `/health` | Status store + jalur basis data + jumlah baris |
| POST | `/auth/login` | Login email/password → `{ token, expiresAtUtc, profile }` (token disimpan trace-web sebagai cookie `httpOnly`) |
| POST | `/auth/logout` | Cabut sesi token yang dipakai |
| GET | `/auth/me` | Profil + hak + konteks produksi pemilik token |
| PUT | `/auth/change-password` | Ganti password sendiri (paksa saat login pertama) |
| GET | `/auth/sessions` | Sesi aktif — admin melihat semua, selain itu hanya miliknya |
| POST | `/auth/sessions/{id}/revoke` | Hentikan sesi dari server |
| POST | `/auth/verify-pin` | PIN studio konfigurasi (warisan; saat enforcement tetap butuh login + hak master/akun) |
| GET | `/accounts` / `/accounts/permissions` | Daftar akun & katalog hak (`admin.accounts`) |
| POST/PUT | `/accounts` | Buat akun, ubah nama/status/hak, reset password (`admin.accounts`) |
| GET | `/master/catalog` · `/master/catalog/active` | Katalog master penuh (`admin.master`) / pilihan aktif |
| POST | `/master/catalog/{family\|sku\|shift\|line\|stage\|defect}` | Tambah/ubah master (`admin.master`) |
| PUT | `/master/catalog/{entity}/{id}/status` | Nonaktifkan/aktifkan master (`admin.master`) |
| GET | `/production/current` | Sesi produksi aktif + daftar WO + versi konteks |
| POST | `/production/start` | Mulai sesi (shift/line/SKU + banyak WO + WO aktif) |
| PUT | `/production/active-work-order` | Pindah WO aktif — versi konteks naik |
| POST | `/production/work-orders` | Tambah WO ke sesi berjalan |
| DELETE | `/production/end` | Akhiri sesi produksi |
| GET | `/config`, `/config/public` | Konfigurasi publik tanpa `adminPin` |
| PUT | `/config` | Patch konfigurasi (`admin.master`); kunci `skus`/`lines`/`shifts` ditolak |
| POST | `/config/reset` | Reset konfigurasi default (butuh admin) |
| GET/POST/DELETE | `/master/lists` | Master teks lama: lot, operator, tujuan, tindakan rework |
| GET/PUT | `/session/context` | Konteks default mode demo; ditolak saat enforcement aktif |
| GET/POST/DELETE | `/traceability/scan-state` | Snapshot scan, aksi print/clear/removeItem |
| POST | `/traceability/scans` | Scan OK / NG / REWORK (hak `scan.unit` / `ng.record`) |
| GET | `/traceability/records` | Database trace (`history.read`) |
| GET | `/traceability/records/{id}` | Detail unit / inner box / outer box |
| GET | `/traceability/daily-summary` | Rekap harian + First Pass Yield |
| GET | `/traceability/home-stats` | Metrik hero halaman publik |
| GET | `/traceability/bridge` | Payload printer (BARTENDER_CSV/JSON_API/ZPL_RAW/TSPL_RAW) |
| GET | `/traceability/export` | Unduh CSV (BOM UTF-8) |
| GET | `/labels` · `/labels/sequence` | Ringkasan stok label NG + kondisi sequence penerbitan |
| POST | `/labels/batches` | Generate batch ID label (`print.manage`; idempoten lewat `idempotencyKey`) |
| GET | `/labels/batches` · `/labels/batches/{id}` · `/labels/labels` | Daftar batch, rincian ID, label (filter tanggal WIB + pagination) |
| POST | `/labels/print-jobs` | Job cetak FIRST/REPRINT subset atau satu batch → CSV NiceLabel |
| GET | `/labels/print-jobs` · `/labels/print-jobs/{id}` · `/export.csv` | Riwayat cetak + unduhan CSV kontrak kolom tetap |
| POST | `/labels/print-jobs/{id}/confirm` | Operator mencatat hasil cetak fisik (ekspor saja tidak menghitung tercetak) |
| GET | `/labels/resolve?value` | Payload/ID hasil scan → record label (bukti cetak balik) |
| POST | `/labels/sequence/reconcile` | Pulihkan lantai sequence setelah backup tertinggal (prosedur restore) |
| GET | `/ng/summary` | Ringkasan karantina, Uji ulang, Tahan QC, dan OK akhir hari ini (WIB) + hak pelaku |
| GET | `/ng/stations` | Pos QC + defect aktif keluarga SKU sesi pelaku (dropdown server-side) |
| GET | `/ng/units` · `/ng/units/{unitRef}` | Daftar unit + riwayat lengkap satu unit (`id`/serial/label internal) |
| POST | `/ng/records/ng` | NG pertama mengikat label internal → Karantina; NG ulang hanya dari Uji ulang (`ng.record`) |
| POST | `/ng/records/rework` | Perbaikan selesai: +1 percobaan, kembali ke Uji ulang (`ng.record`) |
| POST | `/ng/records/ok` | OK akhir mode serial saja atau pasangan label + serial hasil rework (`scan.unit`) |

Katalog hak operasi (`admin.accounts` menyerahkannya ke UI):
`scan.unit`, `scan.inner`, `scan.outer`, `ng.record`, `print.manage`, `history.read`,
`admin.master`, `admin.accounts`. Menu di `trace-web` ditampilkan berdasarkan hak yang dikembalikan
`/auth/me`, dan backend tetap menolak walau UI dimanipulasi. Hak `print.manage` (Generate & Cetak
Label) dipetakan ke izin UI `traceability.label` — terpisah dari `traceability.write` (scan) sehingga
akun bagian cetak tidak membuka layar scan.

## Basis data & persistensi

Fase 1 memindahkan akun, hak, master produksi, sesi produksi, dan work order ke **PostgreSQL**
(`Trace:Db:ConnectionString`). Skema dibuat oleh migrasi SQL terversi yang
ditanam di aset assembly (`Traceability.Infrastructure/Migrations/*.sql`) dan dicatat di tabel
`schema_versions`; migrasi berjalan otomatis saat start dan **idempoten** — dijalankan ulang tidak
menghasilkan duplikasi data demo.

Engine scan lama (unit, inner/outer box, riwayat) masih berada di store in-memory dan dibangun
kembali dari seed saat proses start. Mengganti provider cukup di `ServiceRegistration.cs`
(`TraceDb`/`ITraceStore`) tanpa mengubah controller maupun frontend.

Fase 2 menambahkan stok label QR internal NG di basis data yang sama (migrasi `0003_label_stock.sql`):
`label_sequences` (alokasi ID tidak pernah diulang), `label_batches`, `ng_labels` (ID & payload unik,
status `AVAILABLE/BOUND/VOID`), `print_jobs`, dan `print_job_labels`. Selain itu ada **catatan
penerbitan (ledger)** berupa berkas append-only di luar database — default `data/label-issuance.log`,
di container dipisah ke volume sendiri. Ledger inilah yang menghentikan generate
(`409 SEQUENCE_LAG`) ketika backup yang dipulihkan tertinggal dari label yang masih beredar;
pulihkan dengan `POST /api/v1/labels/sequence/reconcile`. Lihat
[docs/traceability/02-Label-NG-Implementasi.md](docs/traceability/02-Label-NG-Implementasi.md) §6.

Fase 3 menambahkan alur karantina di migrasi `0004_ng_rework.sql`: `units` (status
`NG_QUARANTINE/REWORK_RETEST/OK_FINAL/QC_HOLD`, hitungan `attempts`, WO asal & tujuan),
`unit_ng_events` (satu baris per kejadian, `UNIQUE(unit_id, seq)`), `unit_rework_events`
(`UNIQUE(unit_id, attempt_no)`), `unit_ok_scans` (satu hasil OK per unit, serial unik), dan
`scan_request_keys` (kunci idempotensi). Setiap operasi tulis berjalan dalam satu transaksi
yang diawali penulisan kunci idempotensi; transisi status dijaga `UPDATE … WHERE status = …`
plus constraint unik, sehingga dua operator tidak dapat memindahkan unit yang sama dua kali.
Batas percobaan per unit diatur `Trace:Ng:MaxAttempts` (default 3). Rancangan transisi,
contoh request/response, dan bukti histori serial ada di
[docs/traceability/03-NG-Rework-Implementasi.md](docs/traceability/03-NG-Rework-Implementasi.md).

## Deployment

```powershell
cd deployment
copy .env.example .env    # isi TRACE_POSTGRES_PASSWORD, TRACE_INTERNAL_API_KEY, admin awal
docker compose up -d --build
```

- `nginx` → `http://<server>:8080` (port publik, ubah lewat `TRACE_PUBLIC_PORT`).
- `postgres:5432`, `trace-web:3000` dan `trace-api:8080` hanya di network internal compose.
- Health check publik: `GET http://<server>:8080/healthz`.
- Basis data PostgreSQL 17 di volume named `trace-postgres` — tetap ada saat image diganti.
- Catatan penerbitan label di volume named `trace-label-ledger` (`/var/lib/trace-labels`) — **jangan**
  ikut dipulihkan saat mengembalikan backup DB yang lebih tua.

Variable fondasi (lihat `deployment/.env.example`): `TRACE_POSTGRES_PASSWORD`, `TRACE_AUTH_ENFORCED`,
`TRACE_SESSION_LIFETIME_HOURS`, `TRACE_BOOTSTRAP_EMAIL`, `TRACE_BOOTSTRAP_PASSWORD`,
`TRACE_LABEL_MAX_PER_REQUEST`, `TRACE_LABEL_LEDGER_PATH`, `TRACE_NG_MAX_ATTEMPTS`.

### Backup & pulih

```powershell
# Backup (hentikan API sebentar agar database & ledger berpasangan)
docker compose stop trace-api
docker compose exec -T postgres pg_dump -U traceability -Fc traceability > traceability.dump
docker cp lelco-traceability-trace-api-1:/var/lib/trace-labels ./backup-ledger
docker compose start trace-api

# Pulih — HANYA basis data; ledger penerbitan tidak boleh ikut kembali ke masa lalu
docker compose stop trace-api
docker compose exec -T postgres pg_restore -U traceability -d traceability --clean --if-exists < traceability.dump
docker compose start trace-api
# lalu baca GET /api/v1/labels/sequence; bila consistent=false jalankan sequence/reconcile
```

Di PowerShell 5.1, redirect `>` merusak data biner; jalankan perintah backup/pulih dari bash, atau
dump di dalam container (`pg_dump ... -f /tmp/x.dump`) lalu `docker cp`. Restore ke instance baru
cukup `pg_restore` lalu start — migrasi yang sudah tercatat di `schema_versions` dilewati, migrasi baru
dijalankan otomatis. Backup ledger (berkas `label-issuance.log`) dianjurkan lebih sering daripada
backup DB karena berkas itu penjaga agar ID lama tidak pernah terbit ulang.

Workflow `.github/workflows/deploy.yml` menjalankan build .NET + lint/typecheck/build Next.js,
menerbitkan image `ghcr.io/<repo>/trace-api` dan `trace-web`, lalu (bila `DEPLOY_ENABLED=true`)
menyalin `deployment/` ke server pabrik dan `docker compose pull && up -d`.

Secret/variable yang dipakai workflow: `DEPLOY_SSH_KEY`, `DEPLOY_HOST`, `DEPLOY_USER` (secrets) dan
`DEPLOY_PATH`, `DEPLOY_ENABLED` (variables).
