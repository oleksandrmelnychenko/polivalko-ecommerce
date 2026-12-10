using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261210140000_QueryOptimizationWave3")]
public sealed class QueryOptimizationWave3 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE EXTENSION IF NOT EXISTS pg_trgm;

        -- =====================================================================
        -- 1. Catalog: stored plain-text description length (eliminates TOAST
        --    double-regex HTML scanning on Console catalog counts & filters)
        -- =====================================================================
        ALTER TABLE catalog.products
            ADD COLUMN IF NOT EXISTS description_plain_length integer
            GENERATED ALWAYS AS (
                length(btrim(regexp_replace(regexp_replace(coalesce(description_html, ''), '<[^>]+>', ' ', 'g'), '(&nbsp;|\s)+', ' ', 'g')))
            ) STORED;

        CREATE INDEX IF NOT EXISTS ix_products_active_desc_len
            ON catalog.products (description_plain_length)
            WHERE NOT is_archived;

        -- =====================================================================
        -- 2. Accounting & POS covering / partial / trigram indexes
        -- =====================================================================
        CREATE INDEX IF NOT EXISTS ix_warehouse_stock_store_product_org
            ON accounting.warehouse_stock (store_id, product_id, org_id)
            INCLUDE (quantity);

        CREATE INDEX IF NOT EXISTS ix_dntrade_settlement_docs_org_partner_ref
            ON accounting.dntrade_settlement_docs (org_src, partner_ref_lower, currency)
            WHERE native_partner_id IS NULL AND partner_ref_lower IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_dntrade_settlement_docs_org_native_partner
            ON accounting.dntrade_settlement_docs (org_src, native_partner_id, currency)
            WHERE native_partner_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_documents_dntrade_cash_orders_active_day
            ON accounting.documents (day DESC, id DESC)
            WHERE source_account = 'valko-dntrade'
              AND entity_type = 'cashOrder'
              AND lower(btrim(coalesce(status, ''))) = 'active'
              AND day IS NOT NULL
              AND total IS NOT NULL
              AND total <> 0;

        CREATE INDEX IF NOT EXISTS ix_documents_source_id_trgm
            ON accounting.documents USING gin (source_id gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_documents_organization_trgm
            ON accounting.documents USING gin (organization gin_trgm_ops)
            WHERE organization IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_documents_agreement_trgm
            ON accounting.documents USING gin (agreement gin_trgm_ops)
            WHERE agreement IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_documents_native_posted_receivable
            ON accounting.documents (native_partner_id, native_org_id)
            WHERE native_partner_id IS NOT NULL
              AND status = 'posted'
              AND ((entity_type = 'invoice' AND kind = 'out')
                   OR (entity_type = 'supplierReturn' AND kind = 'supplierReturn'));

        CREATE INDEX IF NOT EXISTS ix_documents_sales_day_entity
            ON accounting.documents (day, entity_type)
            WHERE total IS NOT NULL
              AND entity_type IN ('invoice', 'customerReturn', 'receipt');

        CREATE INDEX IF NOT EXISTS ix_documents_external_partner_day
            ON accounting.documents (source_account, lower(partner_ref), day DESC)
            WHERE native_partner_id IS NULL AND partner_ref IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_documents_dntrade_in_json_parent
            ON accounting.documents (day)
            WHERE source_account = 'valko-dntrade'
              AND entity_type = 'invoice'
              AND kind = 'in'
              AND status = 'active'
              AND nullif(parent_ref, '') IS NULL
              AND (details ? 'parent_document');

        CREATE INDEX IF NOT EXISTS ix_documents_order_number
            ON accounting.documents (btrim(details->>'number'))
            WHERE entity_type = 'order' AND details ? 'number';

        CREATE INDEX IF NOT EXISTS ix_documents_order_external_id
            ON accounting.documents (lower(btrim(details->>'external_id')))
            WHERE entity_type = 'order' AND details ? 'external_id';

        CREATE INDEX IF NOT EXISTS ix_documents_order_client_external_id
            ON accounting.documents (lower(btrim(details->>'client_external_id')))
            WHERE entity_type = 'order' AND details ? 'client_external_id';

        -- =====================================================================
        -- 3. Delivery, Ordering & Integration indexes
        -- =====================================================================
        CREATE INDEX IF NOT EXISTS ix_np_warehouses_settlement_active_type_num
            ON delivery.np_warehouses (settlement_ref, type, number, name, ref)
            WHERE is_active = true;

        CREATE INDEX IF NOT EXISTS ix_order_items_slug_trgm
            ON ordering.order_items USING gin (slug gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_audit_log_at_desc_id
            ON integration.audit_log (at DESC, id DESC);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX IF EXISTS integration.ix_audit_log_at_desc_id;
        DROP INDEX IF EXISTS ordering.ix_order_items_slug_trgm;
        DROP INDEX IF EXISTS delivery.ix_np_warehouses_settlement_active_type_num;
        DROP INDEX IF EXISTS accounting.ix_documents_order_client_external_id;
        DROP INDEX IF EXISTS accounting.ix_documents_order_external_id;
        DROP INDEX IF EXISTS accounting.ix_documents_order_number;
        DROP INDEX IF EXISTS accounting.ix_documents_dntrade_in_json_parent;
        DROP INDEX IF EXISTS accounting.ix_documents_external_partner_day;
        DROP INDEX IF EXISTS accounting.ix_documents_sales_day_entity;
        DROP INDEX IF EXISTS accounting.ix_documents_native_posted_receivable;
        DROP INDEX IF EXISTS accounting.ix_documents_agreement_trgm;
        DROP INDEX IF EXISTS accounting.ix_documents_organization_trgm;
        DROP INDEX IF EXISTS accounting.ix_documents_source_id_trgm;
        DROP INDEX IF EXISTS accounting.ix_documents_dntrade_cash_orders_active_day;
        DROP INDEX IF EXISTS accounting.ix_dntrade_settlement_docs_org_native_partner;
        DROP INDEX IF EXISTS accounting.ix_dntrade_settlement_docs_org_partner_ref;
        DROP INDEX IF EXISTS accounting.ix_warehouse_stock_store_product_org;
        DROP INDEX IF EXISTS catalog.ix_products_active_desc_len;
        ALTER TABLE catalog.products DROP COLUMN IF EXISTS description_plain_length;
        """);
}
