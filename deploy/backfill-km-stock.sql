-- Trừ bù tồn kho cho hàng khuyến mại của các chứng từ bán hàng ĐÃ GHI SỔ có ngày hạch toán SAU ngày chốt.
-- (Trước bản 2026-12-17 dòng KM không trừ tồn. Đơn từ ngày chốt trở về trước không cần trừ bù:
--  lần import tồn kho theo file MISA tại ngày chốt đã bao gồm.)
--
-- Chạy khi BE ĐANG TẮT, sau khi đã backup DB, TRƯỚC khi mở BE bản mới cho nhân viên dùng.
--   Xem trước (không ghi gì):  psql -h localhost -U <user> -d lamour_db -v cutoff=2026-12-17 -f backfill-km-stock.sql
--   Chạy thật:                 psql -h localhost -U <user> -d lamour_db -v cutoff=2026-12-17 -v apply=1 -f backfill-km-stock.sql
-- Chỉ chạy thật được 1 lần (bảng km_stock_backfill ghi lại lần đã chạy).

\set ON_ERROR_STOP on
BEGIN;

CREATE TEMP TABLE km_lines ON COMMIT DROP AS
SELECT l.product_id, l.warehouse_id, SUM(l.quantity)::int AS qty
FROM sales_order_lines l
JOIN sales_orders o ON o.id = l.sales_order_id
WHERE o.status = 0
  AND l.is_promotion
  AND NOT l.is_deposit_product
  AND l.warehouse_id IS NOT NULL
  AND (o.accounting_date AT TIME ZONE 'UTC')::date > :'cutoff'::date
GROUP BY l.product_id, l.warehouse_id;

SELECT w.name AS kho, p.code AS ma, p.name AS ten_hang,
       COALESCE(s.quantity, 0)          AS dang_co,
       k.qty                            AS km_tru_bu,
       COALESCE(s.quantity, 0) - k.qty  AS con_lai
FROM km_lines k
JOIN products p   ON p.id = k.product_id
JOIN warehouses w ON w.id = k.warehouse_id
LEFT JOIN product_warehouse_stocks s ON s.product_id = k.product_id AND s.warehouse_id = k.warehouse_id
ORDER BY w.name, p.code;

\if :{?apply}
    CREATE TABLE IF NOT EXISTS km_stock_backfill (run_at timestamptz NOT NULL DEFAULT now());
    DO $$
    BEGIN
        IF EXISTS (SELECT 1 FROM km_stock_backfill) THEN
            RAISE EXCEPTION 'Da tru bu KM roi (bang km_stock_backfill co du lieu), khong chay lai.';
        END IF;
    END $$;
    INSERT INTO km_stock_backfill DEFAULT VALUES;

    INSERT INTO product_warehouse_stocks (product_id, warehouse_id, quantity)
    SELECT product_id, warehouse_id, -qty FROM km_lines
    ON CONFLICT (product_id, warehouse_id)
    DO UPDATE SET quantity = product_warehouse_stocks.quantity + EXCLUDED.quantity;

    UPDATE products p SET stock_quantity = p.stock_quantity - k.qty
    FROM (SELECT product_id, SUM(qty)::int AS qty FROM km_lines GROUP BY product_id) k
    WHERE p.id = k.product_id;

    COMMIT;
    \echo '>>> DA TRU BU XONG.'
\else
    ROLLBACK;
    \echo '>>> XEM TRUOC - chua ghi gi. Them -v apply=1 de chay that.'
\endif
