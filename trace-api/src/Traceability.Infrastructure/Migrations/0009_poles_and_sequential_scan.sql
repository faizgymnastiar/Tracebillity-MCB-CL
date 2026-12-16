-- Migrasi 0009: Master Series/Pole per kapasitas inner/outer, snapshot kapasitas di sesi produksi,
-- dan rentang serial berurutan (prefix + start_seq + seq_digits) pada work_orders.

CREATE TABLE IF NOT EXISTS product_poles (
    id             TEXT PRIMARY KEY,
    family_id      TEXT NOT NULL REFERENCES product_families (id),
    code           TEXT NOT NULL,
    name           TEXT NOT NULL,
    pole_count     INTEGER NOT NULL CHECK (pole_count > 0),
    inner_capacity INTEGER NOT NULL CHECK (inner_capacity > 0),
    outer_capacity INTEGER NOT NULL CHECK (outer_capacity > 0),
    status         TEXT NOT NULL CHECK (status IN ('ACTIVE', 'INACTIVE')) DEFAULT 'ACTIVE',
    UNIQUE (family_id, code)
);
CREATE INDEX IF NOT EXISTS idx_product_poles_family ON product_poles (family_id);

-- Seed awal: 1 Pole (12 unit/inner, 10 inner/outer) dan 3 Pole (4 unit/inner, 10 inner/outer)
INSERT INTO product_poles (id, family_id, code, name, pole_count, inner_capacity, outer_capacity, status) VALUES
 ('pole-1p', 'fam-mcb-cl', '1P', 'MCB CL 1 Pole', 1, 12, 10, 'ACTIVE'),
 ('pole-3p', 'fam-mcb-cl', '3P', 'MCB CL 3 Pole', 3,  4, 10, 'ACTIVE')
ON CONFLICT (id) DO NOTHING;

-- Tautkan SKU ke Pole
ALTER TABLE product_skus
    ADD COLUMN IF NOT EXISTS pole_id TEXT REFERENCES product_poles (id);

UPDATE product_skus SET pole_id = 'pole-1p'
WHERE pole_id IS NULL AND (id LIKE 'sku-p1-%' OR upper(code) LIKE '%P1%');

UPDATE product_skus SET pole_id = 'pole-3p'
WHERE pole_id IS NULL AND (id LIKE 'sku-p3-%' OR upper(code) LIKE '%P3%');

UPDATE product_skus SET pole_id = 'pole-1p'
WHERE pole_id IS NULL;

CREATE INDEX IF NOT EXISTS idx_skus_pole ON product_skus (pole_id);

-- Snapshot pole & kapasitas kemasan pada production_sessions agar transaksi historis stabil
ALTER TABLE production_sessions
    ADD COLUMN IF NOT EXISTS pole_id        TEXT,
    ADD COLUMN IF NOT EXISTS pole_code      TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS pole_name      TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS inner_capacity INTEGER NOT NULL DEFAULT 12,
    ADD COLUMN IF NOT EXISTS outer_capacity INTEGER NOT NULL DEFAULT 10;

UPDATE production_sessions s
SET pole_id        = p.id,
    pole_code      = p.code,
    pole_name      = p.name,
    inner_capacity = p.inner_capacity,
    outer_capacity = p.outer_capacity
FROM product_skus k
JOIN product_poles p ON p.id = k.pole_id
WHERE s.sku_id = k.id AND (s.pole_id IS NULL OR s.pole_id = '');

-- Rentang serial berurutan per Work Order
ALTER TABLE work_orders
    ADD COLUMN IF NOT EXISTS serial_prefix TEXT NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS start_seq     BIGINT NOT NULL DEFAULT 1,
    ADD COLUMN IF NOT EXISTS seq_digits    INTEGER NOT NULL DEFAULT 4;
