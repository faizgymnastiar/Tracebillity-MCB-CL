# Rencana Kerja Web 2 (`web-simple`)

**Spec:** ../specs/2026-12-29-web-simple-design.md. Unit rework boleh kembali ke WO asal (disetujui user).

**Batasan:** semua perubahan hanya di branch `web-simple`; `main` tidak disentuh. Batch minimal B51. Compose `lelco-traceability-simple`, folder `/opt/traceability-mcb-simple`, port 8186.

1. **Alur scan backend** - kembalikan `NgWorkflowStore/Service/Entities/Contracts/Controller` dari `1ed7b78`; hapus `WO_SAME`; tambah cek SKU pada OK rework; rework memakai hak `repair.record`; hak station dihapus.
2. **Label dan nomor** - namespace NG/INNER/OUTER, `INT:` ditolak, NG tanpa tanggal/batch, batch B51+, generate WO hanya Inner/Outer, cek batch memakai `inner_batch_id`, migrasi `0100_web_simple.sql`.
3. **Web** - menu lama, layar scan lama, tab Label NG, cookie `trace_simple_*`, penanda "Web 2".
4. **Deploy** - nama Compose, port, workflow khusus branch, panduan persiapan server.
5. **Aplikasi cetak** - dua koneksi, satu status gulungan.

**Uji:** skrip API terhadap PostgreSQL Docker (alur OK, alur NG, penolakan, packing, antrean cetak); lint, typecheck, dan build web di container Node 22; parse PowerShell.

**Kasus yang wajib diuji:** batch kedua di tanggal sama mendapat B52; ganti WO saat unit masih rework; unit NG berulang sampai Tahan QC; label NG manual walau tanggal dikirim; database lama Web 1 tidak dipakai.
