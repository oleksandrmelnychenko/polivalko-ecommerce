using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261206160000_AddPriceBenchmarks")]
public sealed class AddPriceBenchmarks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA IF NOT EXISTS price_benchmarks;

        CREATE TABLE IF NOT EXISTS price_benchmarks.sites (
            id uuid NOT NULL,
            name character varying(200) NOT NULL,
            domain character varying(255) NOT NULL,
            base_url character varying(1000) NOT NULL,
            color character varying(32) NOT NULL,
            is_enabled boolean NOT NULL,
            sort_order integer NOT NULL,
            parser_profile_json jsonb NOT NULL,
            created_at timestamp with time zone NOT NULL,
            updated_at timestamp with time zone NOT NULL,
            CONSTRAINT pk_sites PRIMARY KEY (id)
        );

        CREATE INDEX IF NOT EXISTS ix_sites_domain
            ON price_benchmarks.sites (domain);

        CREATE INDEX IF NOT EXISTS ix_sites_sort_order_name
            ON price_benchmarks.sites (sort_order, name);

        CREATE TABLE IF NOT EXISTS price_benchmarks.workspaces (
            id uuid NOT NULL,
            name character varying(200) NOT NULL,
            description character varying(1000) NULL,
            scope_json jsonb NOT NULL,
            site_ids_json jsonb NOT NULL,
            table_config_json jsonb NOT NULL,
            formula_json jsonb NOT NULL,
            created_at timestamp with time zone NOT NULL,
            updated_at timestamp with time zone NOT NULL,
            CONSTRAINT pk_workspaces PRIMARY KEY (id)
        );

        CREATE INDEX IF NOT EXISTS ix_workspaces_updated_at
            ON price_benchmarks.workspaces (updated_at);

        CREATE TABLE IF NOT EXISTS price_benchmarks.product_competitor_links (
            id uuid NOT NULL,
            product_id uuid NOT NULL,
            site_id uuid NOT NULL,
            product_url character varying(2000) NOT NULL,
            external_title character varying(500) NULL,
            external_sku character varying(200) NULL,
            price numeric(12,2) NULL,
            old_price numeric(12,2) NULL,
            manual_price_override numeric(12,2) NULL,
            in_stock boolean NULL,
            currency character varying(10) NOT NULL,
            source_method character varying(50) NULL,
            last_parsed_at timestamp with time zone NULL,
            last_error character varying(1000) NULL,
            previous_price numeric(12,2) NULL,
            history_json jsonb NOT NULL,
            updated_at timestamp with time zone NOT NULL,
            CONSTRAINT pk_product_competitor_links PRIMARY KEY (id),
            CONSTRAINT fk_product_competitor_links_sites_site_id
                FOREIGN KEY (site_id) REFERENCES price_benchmarks.sites (id) ON DELETE CASCADE
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ix_product_competitor_links_product_id_site_id
            ON price_benchmarks.product_competitor_links (product_id, site_id);

        CREATE INDEX IF NOT EXISTS ix_product_competitor_links_site_id
            ON price_benchmarks.product_competitor_links (site_id);

        CREATE INDEX IF NOT EXISTS ix_product_competitor_links_product_id
            ON price_benchmarks.product_competitor_links (product_id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS price_benchmarks.product_competitor_links;
        DROP TABLE IF EXISTS price_benchmarks.workspaces;
        DROP TABLE IF EXISTS price_benchmarks.sites;
        DROP SCHEMA IF EXISTS price_benchmarks;
        """);
}
