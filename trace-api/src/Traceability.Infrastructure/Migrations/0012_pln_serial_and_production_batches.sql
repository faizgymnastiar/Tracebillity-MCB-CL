-- Migrasi 0012: Kode material PLN resmi per SKU, batch produksi bertanggal pada WO & label,
-- serta pemulihan izin khusus Pos Scan NG (ng.record).

-- 1. Kode material PLN resmi pada product_skus (11 digit, mis. 03250000102).
ALTER TABLE product_skus
    ADD COLUMN IF NOT EXISTS pln_code TEXT NOT NULL DEFAULT '';

UPDATE product_skus SET pln_code = '03250000046' WHERE id = 'sku-p1-02';
UPDATE product_skus SET pln_code = '03250000048' WHERE id = 'sku-p1-04';
UPDATE product_skus SET pln_code = '03250000050' WHERE id = 'sku-p1-06';
UPDATE product_skus SET pln_code = '03250000052' WHERE id = 'sku-p1-10';
UPDATE product_skus SET pln_code = '03250000054' WHERE id = 'sku-p1-16';
UPDATE product_skus SET pln_code = '03250000056' WHERE id = 'sku-p1-20';
UPDATE product_skus SET pln_code = '03250000058' WHERE id = 'sku-p1-25';
UPDATE product_skus SET pln_code = '03250000059' WHERE id = 'sku-p1-35';
UPDATE product_skus SET pln_code = '03250000060' WHERE id = 'sku-p1-50';
UPDATE product_skus SET pln_code = '03250000097' WHERE id = 'sku-p3-10';
UPDATE product_skus SET pln_code = '03250000099' WHERE id = 'sku-p3-16';
UPDATE product_skus SET pln_code = '03250000100' WHERE id = 'sku-p3-20';
UPDATE product_skus SET pln_code = '03250000102' WHERE id = 'sku-p3-25';
UPDATE product_skus SET pln_code = '03250000103' WHERE id = 'sku-p3-35';

-- 2. Tanggal produksi, kode batch (B01..B99), dan tautan batch label otomatis pada work_orders.
ALTER TABLE work_orders
    ADD COLUMN IF NOT EXISTS production_date TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS batch_code      TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS int_batch_id    TEXT,
    ADD COLUMN IF NOT EXISTS inner_batch_id  TEXT,
    ADD COLUMN IF NOT EXISTS outer_batch_id  TEXT;

-- 3. Tanggal produksi, kode batch, dan tautan WO pada label_batches.
ALTER TABLE label_batches
    ADD COLUMN IF NOT EXISTS production_date   TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS batch_code        TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS work_order_id     TEXT,
    ADD COLUMN IF NOT EXISTS work_order_number TEXT NOT NULL DEFAULT '';

CREATE INDEX IF NOT EXISTS idx_label_batches_wo
    ON label_batches (work_order_id, namespace);

CREATE INDEX IF NOT EXISTS idx_label_batches_date_batch
    ON label_batches (production_date, batch_code, namespace);

-- 4. Pulihkan izin khusus Pos Scan NG (ng.record) untuk akun Super Admin.
INSERT INTO account_permissions (account_id, permission)
SELECT DISTINCT account_id, 'ng.record'
FROM account_permissions
WHERE permission IN ('admin.master', 'admin.accounts')
ON CONFLICT DO NOTHING;
