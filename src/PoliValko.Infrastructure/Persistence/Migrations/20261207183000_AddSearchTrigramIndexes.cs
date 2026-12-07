using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261207183000_AddSearchTrigramIndexes")]
public sealed class AddSearchTrigramIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE EXTENSION IF NOT EXISTS pg_trgm;

        -- Catalog search trigram indexes
        CREATE INDEX IF NOT EXISTS ix_products_sku_trgm
            ON catalog.products USING gin (sku gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_categories_name_trgm
            ON catalog.categories USING gin (name gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_brands_name_trgm
            ON catalog.brands USING gin (name gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_product_attributes_value_trgm
            ON catalog.product_attributes USING gin (value gin_trgm_ops);

        -- Ordering search trigram indexes
        CREATE INDEX IF NOT EXISTS ix_orders_customer_name_trgm
            ON ordering.orders USING gin (customer_name gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_orders_customer_email_trgm
            ON ordering.orders USING gin (customer_email gin_trgm_ops)
            WHERE customer_email IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_orders_recipient_name_trgm
            ON ordering.orders USING gin (recipient_name gin_trgm_ops)
            WHERE recipient_name IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_orders_comment_trgm
            ON ordering.orders USING gin (comment gin_trgm_ops)
            WHERE comment IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_orders_internal_note_trgm
            ON ordering.orders USING gin (internal_note gin_trgm_ops)
            WHERE internal_note IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_order_items_name_trgm
            ON ordering.order_items USING gin (name gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_order_items_sku_trgm
            ON ordering.order_items USING gin (sku gin_trgm_ops);

        -- Delivery search trigram indexes
        CREATE INDEX IF NOT EXISTS ix_np_settlements_search_name_trgm
            ON delivery.np_settlements USING gin (search_name gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_np_settlements_area_trgm
            ON delivery.np_settlements USING gin (area gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_np_warehouses_search_text_trgm
            ON delivery.np_warehouses USING gin (search_text gin_trgm_ops);

        -- Accounting search trigram indexes (guarded for schemas created in SQL migrations)
        DO $$
        BEGIN
            IF to_regclass('accounting.supplier_offers') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_supplier_offers_supplier_sku_trgm
                    ON accounting.supplier_offers USING gin (supplier_sku gin_trgm_ops)
                    WHERE supplier_sku IS NOT NULL;
                CREATE INDEX IF NOT EXISTS ix_supplier_offers_supplier_name_trgm
                    ON accounting.supplier_offers USING gin (supplier_name gin_trgm_ops)
                    WHERE supplier_name IS NOT NULL;
            END IF;

            IF to_regclass('accounting.partners') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_partners_title_trgm
                    ON accounting.partners USING gin (title gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ix_partners_source_title_trgm
                    ON accounting.partners USING gin (source_title gin_trgm_ops)
                    WHERE source_title IS NOT NULL;
                CREATE INDEX IF NOT EXISTS ix_partners_note_trgm
                    ON accounting.partners USING gin (note gin_trgm_ops)
                    WHERE note IS NOT NULL;
            END IF;

            IF to_regclass('accounting.documents') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_documents_number_trgm
                    ON accounting.documents USING gin (number gin_trgm_ops)
                    WHERE number IS NOT NULL;
                CREATE INDEX IF NOT EXISTS ix_documents_partner_title_trgm
                    ON accounting.documents USING gin (partner_title gin_trgm_ops)
                    WHERE partner_title IS NOT NULL;
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX IF EXISTS catalog.ix_products_sku_trgm;
        DROP INDEX IF EXISTS catalog.ix_categories_name_trgm;
        DROP INDEX IF EXISTS catalog.ix_brands_name_trgm;
        DROP INDEX IF EXISTS catalog.ix_product_attributes_value_trgm;
        DROP INDEX IF EXISTS ordering.ix_orders_customer_name_trgm;
        DROP INDEX IF EXISTS ordering.ix_orders_customer_email_trgm;
        DROP INDEX IF EXISTS ordering.ix_orders_recipient_name_trgm;
        DROP INDEX IF EXISTS ordering.ix_orders_comment_trgm;
        DROP INDEX IF EXISTS ordering.ix_orders_internal_note_trgm;
        DROP INDEX IF EXISTS ordering.ix_order_items_name_trgm;
        DROP INDEX IF EXISTS ordering.ix_order_items_sku_trgm;
        DROP INDEX IF EXISTS delivery.ix_np_settlements_search_name_trgm;
        DROP INDEX IF EXISTS delivery.ix_np_settlements_area_trgm;
        DROP INDEX IF EXISTS delivery.ix_np_warehouses_search_text_trgm;
        DROP INDEX IF EXISTS accounting.ix_supplier_offers_supplier_sku_trgm;
        DROP INDEX IF EXISTS accounting.ix_supplier_offers_supplier_name_trgm;
        DROP INDEX IF EXISTS accounting.ix_partners_title_trgm;
        DROP INDEX IF EXISTS accounting.ix_partners_source_title_trgm;
        DROP INDEX IF EXISTS accounting.ix_partners_note_trgm;
        DROP INDEX IF EXISTS accounting.ix_documents_number_trgm;
        DROP INDEX IF EXISTS accounting.ix_documents_partner_title_trgm;
        """);
}
