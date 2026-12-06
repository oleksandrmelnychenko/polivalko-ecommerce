using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261206150000_ProductLastCosts")]
public sealed class ProductLastCosts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE IF NOT EXISTS accounting.product_cost_entries (
            document_id uuid NOT NULL REFERENCES accounting.documents(id) ON DELETE CASCADE,
            position integer NOT NULL,
            product_id uuid NOT NULL REFERENCES catalog.products(id) ON DELETE CASCADE,
            day date,
            priority smallint NOT NULL,
            price numeric(12, 2) NOT NULL CHECK (price > 0),
            source_account text NOT NULL,
            PRIMARY KEY (document_id, position)
        );

        CREATE INDEX IF NOT EXISTS ix_product_cost_entries_lookup
            ON accounting.product_cost_entries (product_id, day DESC NULLS LAST, priority DESC, document_id DESC, position DESC);

        CREATE TABLE IF NOT EXISTS accounting.product_last_costs (
            product_id uuid PRIMARY KEY REFERENCES catalog.products(id) ON DELETE CASCADE,
            price numeric(12, 2) NOT NULL CHECK (price > 0),
            day date,
            document_id uuid REFERENCES accounting.documents(id) ON DELETE SET NULL,
            source_account text NOT NULL,
            updated_at timestamptz NOT NULL DEFAULT now()
        );

        CREATE OR REPLACE FUNCTION accounting.cost_document_priority(
            p_source_account text,
            p_entity_type text,
            p_kind text,
            p_status text,
            p_currency text
        ) RETURNS smallint LANGUAGE sql IMMUTABLE AS $$
            SELECT CASE
                WHEN p_source_account = 'polivalko-native'
                     AND p_status = 'posted'
                     AND lower(coalesce(p_currency, 'uah')) IN ('uah', '980', '') THEN
                    CASE
                        WHEN p_entity_type = 'invoice' AND p_kind = 'in' THEN 3::smallint
                        WHEN p_entity_type = 'stockOperation' AND p_kind = 'income' THEN 2::smallint
                        ELSE 0::smallint
                    END
                WHEN p_source_account = 'valko-dntrade'
                     AND p_status = 'active'
                     AND p_entity_type = 'invoice'
                     AND p_kind IN ('in', 'comming')
                     AND lower(coalesce(p_currency, '980')) IN ('uah', '980', '') THEN 1::smallint
                ELSE 0::smallint
            END;
        $$;

        CREATE OR REPLACE FUNCTION accounting.refresh_product_last_costs(p_product_ids uuid[])
        RETURNS void LANGUAGE plpgsql AS $$
        DECLARE
            v_pid uuid;
            v_best record;
        BEGIN
            IF p_product_ids IS NULL OR cardinality(p_product_ids) = 0 THEN
                RETURN;
            END IF;

            -- Deterministic ascending product_id order prevents lock-order deadlocks on concurrent postings.
            FOR v_pid IN
                SELECT DISTINCT pid
                FROM unnest(p_product_ids) AS pid
                WHERE pid IS NOT NULL
                ORDER BY pid
            LOOP
                SELECT e.price, e.day, e.document_id, e.source_account
                INTO v_best
                FROM accounting.product_cost_entries e
                WHERE e.product_id = v_pid
                ORDER BY e.day DESC NULLS LAST, e.priority DESC, e.document_id DESC, e.position DESC
                LIMIT 1;

                IF FOUND THEN
                    INSERT INTO accounting.product_last_costs (product_id, price, day, document_id, source_account, updated_at)
                    VALUES (v_pid, v_best.price, v_best.day, v_best.document_id, v_best.source_account, now())
                    ON CONFLICT (product_id) DO UPDATE SET
                        price = EXCLUDED.price,
                        day = EXCLUDED.day,
                        document_id = EXCLUDED.document_id,
                        source_account = EXCLUDED.source_account,
                        updated_at = now();
                ELSE
                    DELETE FROM accounting.product_last_costs
                    WHERE product_id = v_pid;
                END IF;
            END LOOP;
        END $$;

        CREATE OR REPLACE FUNCTION accounting.sync_document_product_costs()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_old_priority smallint := 0;
            v_new_priority smallint := 0;
            v_affected uuid[] := ARRAY[]::uuid[];
            v_part uuid[];
        BEGIN
            IF TG_OP IN ('UPDATE', 'DELETE') THEN
                v_old_priority := accounting.cost_document_priority(
                    OLD.source_account, OLD.entity_type, OLD.kind, OLD.status, OLD.currency);
            END IF;
            IF TG_OP IN ('INSERT', 'UPDATE') THEN
                v_new_priority := accounting.cost_document_priority(
                    NEW.source_account, NEW.entity_type, NEW.kind, NEW.status, NEW.currency);
            END IF;

            IF v_old_priority = 0 AND v_new_priority = 0 THEN
                RETURN NULL;
            END IF;

            IF TG_OP IN ('UPDATE', 'DELETE') AND v_old_priority > 0 THEN
                WITH removed AS (
                    DELETE FROM accounting.product_cost_entries
                    WHERE document_id = OLD.id
                    RETURNING product_id
                )
                SELECT array_agg(DISTINCT product_id) INTO v_part FROM removed;
                IF v_part IS NOT NULL THEN
                    v_affected := v_affected || v_part;
                END IF;

                -- On DELETE, ON DELETE CASCADE may have already cleared product_cost_entries; also extract from OLD.details.
                IF TG_OP = 'DELETE' AND jsonb_typeof(OLD.details->'products') = 'array' THEN
                    IF OLD.source_account = 'polivalko-native' THEN
                        SELECT array_agg(DISTINCT cp.id) INTO v_part
                        FROM jsonb_array_elements(OLD.details->'products') AS item
                        JOIN catalog.products cp
                          ON cp.id = CASE
                                WHEN (item#>>'{product,id}') ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
                                THEN (item#>>'{product,id}')::uuid
                             END;
                    ELSIF OLD.source_account = 'valko-dntrade' THEN
                        SELECT array_agg(DISTINCT cp.id) INTO v_part
                        FROM jsonb_array_elements(OLD.details->'products') AS item
                        JOIN catalog.products cp
                          ON nullif(item#>>'{product,code}', '') IS NOT NULL
                         AND cp.navkolo_id = 'dntrade-code:' || (item#>>'{product,code}');
                    END IF;
                    IF v_part IS NOT NULL THEN
                        v_affected := v_affected || v_part;
                    END IF;
                END IF;
            END IF;

            IF TG_OP IN ('INSERT', 'UPDATE') AND v_new_priority > 0 AND jsonb_typeof(NEW.details->'products') = 'array' THEN
                IF NEW.source_account = 'polivalko-native' THEN
                    WITH inserted AS (
                        INSERT INTO accounting.product_cost_entries (document_id, position, product_id, day, priority, price, source_account)
                        SELECT NEW.id, t.pos::int, cp.id, NEW.day, v_new_priority, round((t.item->>'price')::numeric, 2), NEW.source_account
                        FROM jsonb_array_elements(NEW.details->'products') WITH ORDINALITY AS t(item, pos)
                        JOIN catalog.products cp
                          ON cp.id = CASE
                                WHEN (t.item#>>'{product,id}') ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
                                THEN (t.item#>>'{product,id}')::uuid
                             END
                        WHERE (t.item->>'price') ~ '^[0-9]{1,9}(\.[0-9]+)?$'
                          AND round((t.item->>'price')::numeric, 2) > 0
                        ON CONFLICT (document_id, position) DO UPDATE SET
                            product_id = EXCLUDED.product_id,
                            day = EXCLUDED.day,
                            priority = EXCLUDED.priority,
                            price = EXCLUDED.price,
                            source_account = EXCLUDED.source_account
                        RETURNING product_id
                    )
                    SELECT array_agg(DISTINCT product_id) INTO v_part FROM inserted;
                ELSIF NEW.source_account = 'valko-dntrade' THEN
                    WITH inserted AS (
                        INSERT INTO accounting.product_cost_entries (document_id, position, product_id, day, priority, price, source_account)
                        SELECT NEW.id, t.pos::int, cp.id, NEW.day, v_new_priority, round((t.item->>'price')::numeric, 2), NEW.source_account
                        FROM jsonb_array_elements(NEW.details->'products') WITH ORDINALITY AS t(item, pos)
                        JOIN catalog.products cp
                          ON nullif(t.item#>>'{product,code}', '') IS NOT NULL
                         AND cp.navkolo_id = 'dntrade-code:' || (t.item#>>'{product,code}')
                        WHERE (t.item->>'price') ~ '^[0-9]{1,9}(\.[0-9]+)?$'
                          AND round((t.item->>'price')::numeric, 2) > 0
                        ON CONFLICT (document_id, position) DO UPDATE SET
                            product_id = EXCLUDED.product_id,
                            day = EXCLUDED.day,
                            priority = EXCLUDED.priority,
                            price = EXCLUDED.price,
                            source_account = EXCLUDED.source_account
                        RETURNING product_id
                    )
                    SELECT array_agg(DISTINCT product_id) INTO v_part FROM inserted;
                END IF;
                IF v_part IS NOT NULL THEN
                    v_affected := v_affected || v_part;
                END IF;
            END IF;

            PERFORM accounting.refresh_product_last_costs(v_affected);
            RETURN NULL;
        END $$;

        LOCK TABLE accounting.documents IN SHARE ROW EXCLUSIVE MODE;

        DROP TRIGGER IF EXISTS maintain_product_last_costs ON accounting.documents;
        CREATE TRIGGER maintain_product_last_costs
            AFTER INSERT OR DELETE OR UPDATE OF source_account, entity_type, kind, status, currency, day, details
            ON accounting.documents
            FOR EACH ROW
            EXECUTE FUNCTION accounting.sync_document_product_costs();

        INSERT INTO accounting.product_cost_entries (document_id, position, product_id, day, priority, price, source_account)
        SELECT d.id, t.pos::int, cp.id, d.day,
               accounting.cost_document_priority(d.source_account, d.entity_type, d.kind, d.status, d.currency),
               round((t.item->>'price')::numeric, 2),
               d.source_account
        FROM accounting.documents d
        CROSS JOIN LATERAL jsonb_array_elements(
            CASE WHEN jsonb_typeof(d.details->'products') = 'array' THEN d.details->'products' ELSE '[]'::jsonb END
        ) WITH ORDINALITY AS t(item, pos)
        JOIN catalog.products cp
          ON cp.navkolo_id = 'dntrade-code:' || (t.item#>>'{product,code}')
        WHERE d.source_account = 'valko-dntrade'
          AND d.status = 'active'
          AND d.entity_type = 'invoice'
          AND d.kind IN ('in', 'comming')
          AND lower(coalesce(d.currency, '980')) IN ('uah', '980', '')
          AND nullif(t.item#>>'{product,code}', '') IS NOT NULL
          AND (t.item->>'price') ~ '^[0-9]{1,9}(\.[0-9]+)?$'
          AND round((t.item->>'price')::numeric, 2) > 0
        UNION ALL
        SELECT d.id, t.pos::int, cp.id, d.day,
               accounting.cost_document_priority(d.source_account, d.entity_type, d.kind, d.status, d.currency),
               round((t.item->>'price')::numeric, 2),
               d.source_account
        FROM accounting.documents d
        CROSS JOIN LATERAL jsonb_array_elements(
            CASE WHEN jsonb_typeof(d.details->'products') = 'array' THEN d.details->'products' ELSE '[]'::jsonb END
        ) WITH ORDINALITY AS t(item, pos)
        JOIN catalog.products cp
          ON cp.id = CASE
                WHEN (t.item#>>'{product,id}') ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'
                THEN (t.item#>>'{product,id}')::uuid
             END
        WHERE d.source_account = 'polivalko-native'
          AND d.status = 'posted'
          AND ((d.entity_type = 'invoice' AND d.kind = 'in') OR (d.entity_type = 'stockOperation' AND d.kind = 'income'))
          AND lower(coalesce(d.currency, 'uah')) IN ('uah', '980', '')
          AND (t.item->>'price') ~ '^[0-9]{1,9}(\.[0-9]+)?$'
          AND round((t.item->>'price')::numeric, 2) > 0
        ON CONFLICT (document_id, position) DO UPDATE SET
            product_id = EXCLUDED.product_id,
            day = EXCLUDED.day,
            priority = EXCLUDED.priority,
            price = EXCLUDED.price,
            source_account = EXCLUDED.source_account;

        INSERT INTO accounting.product_last_costs (product_id, price, day, document_id, source_account, updated_at)
        SELECT DISTINCT ON (e.product_id)
            e.product_id, e.price, e.day, e.document_id, e.source_account, now()
        FROM accounting.product_cost_entries e
        ORDER BY e.product_id, e.day DESC NULLS LAST, e.priority DESC, e.document_id DESC, e.position DESC
        ON CONFLICT (product_id) DO UPDATE SET
            price = EXCLUDED.price,
            day = EXCLUDED.day,
            document_id = EXCLUDED.document_id,
            source_account = EXCLUDED.source_account,
            updated_at = now();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER IF EXISTS maintain_product_last_costs ON accounting.documents;
        DROP FUNCTION IF EXISTS accounting.sync_document_product_costs();
        DROP FUNCTION IF EXISTS accounting.refresh_product_last_costs(uuid[]);
        DROP FUNCTION IF EXISTS accounting.cost_document_priority(text, text, text, text, text);
        DROP TABLE IF EXISTS accounting.product_last_costs;
        DROP TABLE IF EXISTS accounting.product_cost_entries;
        """);
}
