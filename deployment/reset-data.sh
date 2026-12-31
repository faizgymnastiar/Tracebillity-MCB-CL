#!/usr/bin/env bash
# Menghapus SELURUH data web ini (basis data + catatan nomor label) lalu memulai dari nol.
#
#   cd <folder web>/deployment && bash reset-data.sh
#
# Yang direset hanya web di folder tempat script ini berada. Backup dibuat dulu;
# bila backup gagal, tidak ada yang dihapus.
#
# Memulihkan backup (dari folder deployment yang sama, B = folder backup):
#   docker compose stop trace-api trace-web
#   docker compose exec -T postgres psql -U traceability -d traceability -c 'DROP SCHEMA public CASCADE; CREATE SCHEMA public'
#   docker compose exec -T postgres pg_restore -U traceability -d traceability --no-owner --exit-on-error < "$B/database.dump"
#   docker run --rm -i -v <nama-project>_trace-label-ledger:/d postgres:17 sh -c 'rm -f /d/*; tar xf - -C /d' < "$B/nomor-label.tar"
#   docker compose up -d
set -euo pipefail
cd "$(dirname "$0")"

fail() { echo "BATAL: $*" >&2; exit 1; }

# --- Pemeriksaan: belum mengubah apa pun -------------------------------------
[ -f .env ] || fail "file .env tidak ada di $(pwd)."
config=$(docker compose config) || fail "docker compose tidak bisa membaca konfigurasi."
value() { sed -n "s/^ *$1: *//p" <<<"$config" | head -n1 | tr -d "\"'"; }

project=$(sed -n 's/^name: *//p' <<<"$config" | head -n1)
db_volume="${project}_trace-postgres"
ledger_volume="${project}_trace-label-ledger"
email=$(value Trace__BootstrapAdmin__Email)
port=$(docker compose port nginx 80 2>/dev/null | head -n1 | sed 's/.*://' || true)

[[ "$(value Trace__Db__ConnectionString)" == Host=postgres\;* ]] ||
  fail "web ini memakai basis data di luar Docker; script ini tidak bisa meresetnya."
[ -n "$email" ] ||
  fail "TRACE_BOOTSTRAP_EMAIL di .env kosong. Isi dulu, kalau tidak, tidak ada akun untuk login setelah reset."
[ -n "$port" ] || fail "web belum berjalan. Jalankan dulu: docker compose up -d"
for v in "$db_volume" "$ledger_volume"; do
  docker volume inspect "$v" >/dev/null 2>&1 || fail "volume $v tidak ditemukan."
done

sql() { docker compose exec -T postgres psql -U traceability -d traceability -Atc "$1" </dev/null; }
counts="SELECT (SELECT count(*) FROM work_orders) || ' WO, ' || (SELECT count(*) FROM label_batches) || ' batch label, ' || (SELECT count(*) FROM accounts) || ' akun'"
before=$(sql "$counts") || fail "basis data tidak bisa dibaca."

cat <<INFO

  Web          : $project (port $port)
  Folder       : $(pwd)
  Isi sekarang : $before

  AKAN DIHAPUS : semua WO, label, scan, rework, packing, riwayat, akun, pengaturan,
                 dan nomor urut Generate ID (mulai lagi dari 0001).
  SESUDAHNYA   : daftar produk kembali ke bawaan; login hanya dengan $email.

INFO
read -r -p "Ketik HAPUS $port untuk melanjutkan: " answer || true
[ "${answer:-}" = "HAPUS $port" ] || fail "tidak dikonfirmasi. Tidak ada yang dihapus."

# --- Backup ------------------------------------------------------------------
trap 'echo "Gagal sebelum penghapusan. Data tidak dihapus; web dinyalakan lagi." >&2; docker compose up -d' ERR
backup="${TRACE_BACKUP_DIR:-$HOME/trace-backup}/$project-$(date +%Y%m%d-%H%M%S)"
umask 077
mkdir -p "$backup"
echo "Menghentikan web dan membuat backup..."
docker compose stop trace-web trace-api
docker compose exec -T postgres pg_dump -U traceability -d traceability -Fc </dev/null >"$backup/database.dump"
docker compose exec -T postgres pg_restore --list <"$backup/database.dump" >/dev/null
docker run --rm -v "$ledger_volume:/d:ro" postgres:17 tar cf - -C /d . >"$backup/nomor-label.tar"
tar tf "$backup/nomor-label.tar" >/dev/null
echo "Backup tersimpan: $backup"

# --- Hapus & mulai dari nol --------------------------------------------------
docker compose down
trap 'echo "Reset berhenti di tengah jalan. Backup ada di: $backup" >&2' ERR
docker volume rm "$db_volume" "$ledger_volume"
docker compose up -d

echo "Menunggu web siap..."
for _ in $(seq 1 60); do
  if curl -fsS "http://127.0.0.1:$port/healthz" >/dev/null 2>&1; then
    echo
    echo "SELESAI. Isi sekarang: $(sql "$counts")"
    docker compose logs --no-log-prefix trace-api | grep 'Admin awal' || true
    echo "Backup data lama: $backup"
    exit 0
  fi
  sleep 2
done
docker compose ps
echo "Data sudah dikosongkan, tetapi web belum menjawab. Periksa: docker compose logs --tail=60 trace-api" >&2
echo "Backup data lama: $backup" >&2
exit 1
