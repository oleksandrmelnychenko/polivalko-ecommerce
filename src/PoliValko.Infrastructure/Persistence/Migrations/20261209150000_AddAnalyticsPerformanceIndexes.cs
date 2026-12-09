using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261209150000_AddAnalyticsPerformanceIndexes")]
public sealed class AddAnalyticsPerformanceIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE INDEX IF NOT EXISTS ix_order_refunds_status_completed_at
            ON ordering.order_refunds (status, completed_at)
            WHERE completed_at IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_products_lower_navkolo_id
            ON catalog.products (lower(navkolo_id))
            WHERE navkolo_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_product_attributes_product_lower_name
            ON catalog.product_attributes (product_id, lower(btrim(name)));

        DO $$
        BEGIN
            IF to_regclass('accounting.documents') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_documents_archived_day_id
                    ON accounting.documents (day, id)
                    WHERE native_partner_id IS NULL;

                CREATE INDEX IF NOT EXISTS ix_documents_day_desc_id
                    ON accounting.documents (day DESC, id DESC)
                    WHERE day IS NOT NULL;

                CREATE INDEX IF NOT EXISTS ix_documents_entity_day_desc_id
                    ON accounting.documents (entity_type, day DESC, id DESC)
                    WHERE day IS NOT NULL;

                CREATE INDEX IF NOT EXISTS ix_documents_receipts_day_id
                    ON accounting.documents (day, id)
                    WHERE entity_type = 'receipt';

                CREATE INDEX IF NOT EXISTS ix_documents_incoming_day_id
                    ON accounting.documents (day, id)
                    WHERE (entity_type = 'invoice' AND kind = 'in')
                       OR (entity_type = 'stockOperation' AND kind = 'income');

                CREATE INDEX IF NOT EXISTS ix_documents_native_partner_day
                    ON accounting.documents (native_partner_id, day DESC)
                    WHERE native_partner_id IS NOT NULL;

                CREATE INDEX IF NOT EXISTS ix_documents_native_org_day
                    ON accounting.documents (native_org_id, day DESC)
                    WHERE native_partner_id IS NOT NULL AND native_org_id IS NOT NULL;

                CREATE INDEX IF NOT EXISTS ix_documents_pos_org_day
                    ON accounting.documents (native_org_id, day DESC, id DESC)
                    WHERE source_account = 'polivalko-native'
                      AND status = 'posted'
                      AND details->>'origin' = 'pos';

                CREATE INDEX IF NOT EXISTS ix_documents_pos_order_id
                    ON accounting.documents ((details->'pos'->>'orderId'))
                    WHERE source_account = 'polivalko-native'
                      AND entity_type = 'invoice'
                      AND kind = 'out'
                      AND status = 'posted'
                      AND details->>'origin' = 'pos'
                      AND details->'pos'->>'orderId' IS NOT NULL;

                CREATE INDEX IF NOT EXISTS ix_documents_source_lower_id_entity
                    ON accounting.documents (source_account, lower(source_id), entity_type);
            END IF;

            IF to_regclass('accounting.inventory_lines') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_inventory_lines_code_unit
                    ON accounting.inventory_lines (lower(code), report_id)
                    WHERE nullif(btrim(unit), '') IS NOT NULL;
            END IF;

            IF to_regclass('accounting.money_transactions') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_money_transactions_kind_day
                    ON accounting.money_transactions (kind, day DESC);
            END IF;

            IF to_regclass('accounting.order_shipments') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_order_shipments_posted_at
                    ON accounting.order_shipments (posted_at);
            END IF;

            IF to_regclass('accounting.order_returns') IS NOT NULL THEN
                CREATE INDEX IF NOT EXISTS ix_order_returns_posted_at
                    ON accounting.order_returns (posted_at);
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX IF EXISTS ordering.ix_order_refunds_status_completed_at;
        DROP INDEX IF EXISTS catalog.ix_products_lower_navkolo_id;
        DROP INDEX IF EXISTS catalog.ix_product_attributes_product_lower_name;
        DROP INDEX IF EXISTS accounting.ix_documents_archived_day_id;
        DROP INDEX IF EXISTS accounting.ix_documents_day_desc_id;
        DROP INDEX IF EXISTS accounting.ix_documents_entity_day_desc_id;
        DROP INDEX IF EXISTS accounting.ix_documents_receipts_day_id;
        DROP INDEX IF EXISTS accounting.ix_documents_incoming_day_id;
        DROP INDEX IF EXISTS accounting.ix_documents_native_partner_day;
        DROP INDEX IF EXISTS accounting.ix_documents_native_org_day;
        DROP INDEX IF EXISTS accounting.ix_documents_pos_org_day;
        DROP INDEX IF EXISTS accounting.ix_documents_pos_order_id;
        DROP INDEX IF EXISTS accounting.ix_documents_source_lower_id_entity;
        DROP INDEX IF EXISTS accounting.ix_inventory_lines_code_unit;
        DROP INDEX IF EXISTS accounting.ix_money_transactions_kind_day;
        DROP INDEX IF EXISTS accounting.ix_order_shipments_posted_at;
        DROP INDEX IF EXISTS accounting.ix_order_returns_posted_at;
        """);
}
