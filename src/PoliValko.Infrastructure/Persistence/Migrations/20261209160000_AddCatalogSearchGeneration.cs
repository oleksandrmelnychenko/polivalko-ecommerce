using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261209160000_AddCatalogSearchGeneration")]
public sealed class AddCatalogSearchGeneration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE IF NOT EXISTS catalog.search_generation (
            scope text PRIMARY KEY,
            generation bigint NOT NULL DEFAULT 1,
            updated_at timestamptz NOT NULL DEFAULT now()
        );

        INSERT INTO catalog.search_generation (scope, generation, updated_at)
        VALUES
            ('storefront', 1, now()),
            ('console', 1, now()),
            ('supplier_availability', 1, now())
        ON CONFLICT (scope) DO NOTHING;

        CREATE OR REPLACE FUNCTION catalog.bump_search_generation()
        RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            -- Lock target scope rows in deterministic ascending order to prevent lock-order deadlocks.
            PERFORM 1
            FROM catalog.search_generation
            WHERE scope = ANY(TG_ARGV)
            ORDER BY scope
            FOR UPDATE;

            UPDATE catalog.search_generation
            SET generation = generation + 1,
                updated_at = now()
            WHERE scope = ANY(TG_ARGV);

            RETURN NULL;
        END $$;

        DROP TRIGGER IF EXISTS trg_search_gen_products ON catalog.products;
        CREATE TRIGGER trg_search_gen_products
            AFTER INSERT OR UPDATE OR DELETE ON catalog.products
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront', 'supplier_availability');

        DROP TRIGGER IF EXISTS trg_search_gen_product_prices ON catalog.product_prices;
        CREATE TRIGGER trg_search_gen_product_prices
            AFTER INSERT OR UPDATE OR DELETE ON catalog.product_prices
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('supplier_availability');

        DROP TRIGGER IF EXISTS trg_search_gen_categories ON catalog.categories;
        CREATE TRIGGER trg_search_gen_categories
            AFTER INSERT OR UPDATE OR DELETE ON catalog.categories
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront');

        DROP TRIGGER IF EXISTS trg_search_gen_product_attributes ON catalog.product_attributes;
        CREATE TRIGGER trg_search_gen_product_attributes
            AFTER INSERT OR UPDATE OR DELETE ON catalog.product_attributes
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront');

        DROP TRIGGER IF EXISTS trg_search_gen_product_label_links ON catalog.product_label_links;
        CREATE TRIGGER trg_search_gen_product_label_links
            AFTER INSERT OR UPDATE OR DELETE ON catalog.product_label_links
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront');

        DROP TRIGGER IF EXISTS trg_search_gen_product_labels ON catalog.product_labels;
        CREATE TRIGGER trg_search_gen_product_labels
            AFTER INSERT OR UPDATE OR DELETE ON catalog.product_labels
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront');

        DROP TRIGGER IF EXISTS trg_search_gen_brands ON catalog.brands;
        CREATE TRIGGER trg_search_gen_brands
            AFTER INSERT OR UPDATE OR DELETE ON catalog.brands
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront');

        DROP TRIGGER IF EXISTS trg_search_gen_attribute_definitions ON catalog.attribute_definitions;
        CREATE TRIGGER trg_search_gen_attribute_definitions
            AFTER INSERT OR UPDATE OR DELETE ON catalog.attribute_definitions
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront');

        DROP TRIGGER IF EXISTS trg_search_gen_product_images ON catalog.product_images;
        CREATE TRIGGER trg_search_gen_product_images
            AFTER INSERT OR UPDATE OR DELETE ON catalog.product_images
            FOR EACH STATEMENT
            EXECUTE FUNCTION catalog.bump_search_generation('console', 'storefront');

        DO $$
        BEGIN
            IF to_regclass('accounting.supplier_offers') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_supplier_offers ON accounting.supplier_offers;
                CREATE TRIGGER trg_search_gen_supplier_offers
                    AFTER INSERT OR UPDATE OR DELETE ON accounting.supplier_offers
                    FOR EACH STATEMENT
                    EXECUTE FUNCTION catalog.bump_search_generation('console', 'supplier_availability');
            END IF;

            IF to_regclass('accounting.supplier_shop_settings') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_supplier_shop_settings ON accounting.supplier_shop_settings;
                CREATE TRIGGER trg_search_gen_supplier_shop_settings
                    AFTER INSERT OR UPDATE OR DELETE ON accounting.supplier_shop_settings
                    FOR EACH STATEMENT
                    EXECUTE FUNCTION catalog.bump_search_generation('supplier_availability');
            END IF;

            IF to_regclass('accounting.partners') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_partners ON accounting.partners;
                CREATE TRIGGER trg_search_gen_partners
                    AFTER INSERT OR UPDATE OR DELETE ON accounting.partners
                    FOR EACH STATEMENT
                    EXECUTE FUNCTION catalog.bump_search_generation('console', 'supplier_availability');
            END IF;

            IF to_regclass('accounting.references') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_references ON accounting.references;
                CREATE TRIGGER trg_search_gen_references
                    AFTER INSERT OR UPDATE OR DELETE ON accounting.references
                    FOR EACH STATEMENT
                    EXECUTE FUNCTION catalog.bump_search_generation('console');
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER IF EXISTS trg_search_gen_products ON catalog.products;
        DROP TRIGGER IF EXISTS trg_search_gen_product_prices ON catalog.product_prices;
        DROP TRIGGER IF EXISTS trg_search_gen_categories ON catalog.categories;
        DROP TRIGGER IF EXISTS trg_search_gen_product_attributes ON catalog.product_attributes;
        DROP TRIGGER IF EXISTS trg_search_gen_product_label_links ON catalog.product_label_links;
        DROP TRIGGER IF EXISTS trg_search_gen_product_labels ON catalog.product_labels;
        DROP TRIGGER IF EXISTS trg_search_gen_brands ON catalog.brands;
        DROP TRIGGER IF EXISTS trg_search_gen_attribute_definitions ON catalog.attribute_definitions;
        DROP TRIGGER IF EXISTS trg_search_gen_product_images ON catalog.product_images;

        DO $$
        BEGIN
            IF to_regclass('accounting.supplier_offers') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_supplier_offers ON accounting.supplier_offers;
            END IF;
            IF to_regclass('accounting.supplier_shop_settings') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_supplier_shop_settings ON accounting.supplier_shop_settings;
            END IF;
            IF to_regclass('accounting.partners') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_partners ON accounting.partners;
            END IF;
            IF to_regclass('accounting.references') IS NOT NULL THEN
                DROP TRIGGER IF EXISTS trg_search_gen_references ON accounting.references;
            END IF;
        END $$;

        DROP FUNCTION IF EXISTS catalog.bump_search_generation();
        DROP TABLE IF EXISTS catalog.search_generation;
        """);
}
