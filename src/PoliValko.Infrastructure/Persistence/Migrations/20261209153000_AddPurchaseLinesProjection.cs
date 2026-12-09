using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261209153000_AddPurchaseLinesProjection")]
public sealed class AddPurchaseLinesProjection : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE IF NOT EXISTS accounting.purchase_lines (
            document_id uuid NOT NULL REFERENCES accounting.documents(id) ON DELETE CASCADE,
            position integer NOT NULL,
            doc_number text,
            day date,
            source_account text NOT NULL,
            entity_type text NOT NULL,
            kind text NOT NULL,
            doc_status text,
            org_key text,
            store_key text,
            product_key text,
            product_ref text,
            external_code text,
            unit_key text,
            doc_stamp text,
            loaded text NOT NULL,
            qty numeric,
            amount numeric,
            unit_price numeric,
            uah boolean NOT NULL,
            cost_eligible boolean NOT NULL,
            cost_ok boolean NOT NULL,
            receipt_ok boolean NOT NULL,
            native_partner_id uuid,
            partner_ref text,
            partner_key text,
            partner_title text,
            raw_partner_title text,
            PRIMARY KEY (document_id, position)
        );

        CREATE INDEX IF NOT EXISTS ix_purchase_lines_cost_lookup
            ON accounting.purchase_lines (source_account, org_key, store_key, product_key, day DESC)
            WHERE cost_eligible AND uah;

        CREATE INDEX IF NOT EXISTS ix_purchase_lines_dntrade_code
            ON accounting.purchase_lines (org_key, store_key, external_code, day DESC)
            WHERE cost_eligible AND uah AND source_account = 'valko-dntrade' AND loaded = '1'
              AND nullif(external_code, '') IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_purchase_lines_receipt_latest
            ON accounting.purchase_lines (source_account, org_key, store_key, product_ref, external_code, day DESC)
            WHERE cost_eligible AND entity_type = 'invoice' AND kind = 'in'
              AND (source_account = 'polivalko-native' OR (source_account = 'valko-dntrade' AND loaded = '1'));

        CREATE INDEX IF NOT EXISTS ix_purchase_lines_product_ref
            ON accounting.purchase_lines (source_account, product_ref, day DESC NULLS LAST, document_id DESC)
            WHERE entity_type = 'invoice' AND nullif(product_ref, '') IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_purchase_lines_external_code
            ON accounting.purchase_lines (external_code, day DESC NULLS LAST, document_id DESC)
            WHERE entity_type = 'invoice' AND source_account = 'valko-dntrade'
              AND nullif(external_code, '') IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_partners_source_lower_id
            ON accounting.partners (source_account, lower(source_id))
            WHERE source_id IS NOT NULL;

        CREATE OR REPLACE FUNCTION accounting.purchase_line_doc_mode(
            p_source_account text,
            p_entity_type text,
            p_kind text,
            p_status text,
            p_details jsonb
        ) RETURNS smallint LANGUAGE sql IMMUTABLE AS $$
            SELECT CASE
                WHEN (p_entity_type, p_kind) IN (('invoice', 'in'), ('stockOperation', 'income'))
                     AND (
                         (p_source_account = 'polivalko-native' AND p_status = 'posted')
                         OR (
                             p_source_account <> 'polivalko-native'
                             AND lower(coalesce(p_status, '')) IN ('active', 'активний', 'активна', 'posted')
                             AND coalesce(lower(p_details->>'status'), 'active') IN ('active', 'активний', 'активна', 'posted')
                             AND coalesce(lower(p_details->>'type'), 'in') IN ('in', '2')
                         )
                     )
                THEN 2::smallint
                WHEN p_entity_type = 'invoice'
                     AND p_kind IN ('in', 'comming')
                     AND coalesce(p_status, '') NOT IN ('cancelled', 'deleted')
                THEN 1::smallint
                ELSE 0::smallint
            END;
        $$;

        CREATE OR REPLACE FUNCTION accounting.sync_document_purchase_lines()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_old_mode smallint := 0;
            v_new_mode smallint := 0;
            v_org_key text;
            v_doc_stamp text;
            v_loaded text;
            v_uah boolean;
            v_extras text;
            v_extras_ok boolean;
            v_partner_key text;
            v_raw_partner_title text;
        BEGIN
            IF TG_OP = 'UPDATE' THEN
                v_old_mode := accounting.purchase_line_doc_mode(
                    OLD.source_account, OLD.entity_type, OLD.kind, OLD.status, OLD.details);
            END IF;
            v_new_mode := accounting.purchase_line_doc_mode(
                NEW.source_account, NEW.entity_type, NEW.kind, NEW.status, NEW.details);

            IF v_old_mode = 0 AND v_new_mode = 0 THEN
                RETURN NULL;
            END IF;

            IF TG_OP = 'UPDATE' AND v_old_mode > 0 THEN
                DELETE FROM accounting.purchase_lines
                WHERE document_id = OLD.id;
            END IF;

            IF v_new_mode > 0 AND jsonb_typeof(NEW.details->'products') = 'array' THEN
                v_org_key := lower(coalesce(NEW.native_org_id::text, nullif(NEW.organization_id, ''), NEW.details#>>'{organization,external_id}'));
                v_doc_stamp := NEW.details->>'date';
                v_loaded := coalesce(NEW.details->>'load', '1');
                v_uah := lower(coalesce(NEW.currency, '')) IN ('uah', '980')
                     AND coalesce(lower(NEW.details->>'currency_iso'), 'uah') IN ('uah', '980');
                v_extras := NEW.details->>'extra_costs';
                v_extras_ok := v_extras IS NULL
                     OR v_extras IN ('[]', '{}')
                     OR coalesce(accounting.stock_number(v_extras) = 0, false);
                v_partner_key := coalesce(NEW.native_partner_id::text, nullif(NEW.partner_ref, ''), NEW.details#>>'{partner,external_id}');
                v_raw_partner_title := NEW.details#>>'{partner,title}';

                WITH raw_lines AS (
                    SELECT t.pos::int AS position,
                           lower(coalesce(nullif(t.l#>>'{store,external_id}', ''), nullif(t.l#>>'{store,id}', ''), NEW.native_store_id::text)) AS store_key,
                           CASE
                               WHEN nullif(t.l#>>'{product,id}', '') IS NOT NULL THEN 'id:' || lower(t.l#>>'{product,id}')
                               ELSE 'code:' || lower(t.l#>>'{product,code}')
                           END AS product_key,
                           lower(t.l#>>'{product,id}') AS product_ref,
                           lower(t.l#>>'{product,code}') AS external_code,
                           lower(coalesce(
                               nullif(t.l#>>'{product,unit,external_id}', ''),
                               nullif(t.l#>>'{product,unit,id}', ''),
                               nullif(t.l#>>'{product,unit,title}', ''),
                               CASE WHEN jsonb_typeof(t.l#>'{product,unit}') IN ('number', 'string') THEN t.l#>>'{product,unit}' END,
                               CASE WHEN NEW.source_account = 'polivalko-native' THEN 'catalog-base' END
                           )) AS unit_key,
                           accounting.stock_number(t.l->>'quantity') AS qty,
                           accounting.stock_number(t.l->>'total') AS amount,
                           accounting.stock_number(t.l->>'price') AS unit_price
                    FROM jsonb_array_elements(NEW.details->'products') WITH ORDINALITY AS t(l, pos)
                ),
                doc_flags AS (
                    SELECT
                        coalesce(round(sum(amount), 2) = round(NEW.total, 2), false) AS total_matches,
                        coalesce(bool_and(qty IS NOT NULL AND qty > 0 AND amount IS NOT NULL AND amount > 0), false) AS cost_lines_ok,
                        coalesce(bool_and(qty IS NOT NULL AND qty > 0 AND amount IS NOT NULL AND amount >= 0), false) AS receipt_lines_ok
                    FROM raw_lines
                )
                INSERT INTO accounting.purchase_lines (
                    document_id, position, doc_number, day, source_account, entity_type, kind, doc_status,
                    org_key, store_key, product_key, product_ref, external_code, unit_key,
                    doc_stamp, loaded, qty, amount, unit_price, uah, cost_eligible, cost_ok, receipt_ok,
                    native_partner_id, partner_ref, partner_key, partner_title, raw_partner_title
                )
                SELECT NEW.id, rl.position, NEW.number, NEW.day, NEW.source_account, NEW.entity_type, NEW.kind, NEW.status,
                       v_org_key, rl.store_key, rl.product_key, rl.product_ref, rl.external_code, rl.unit_key,
                       v_doc_stamp, v_loaded, rl.qty, rl.amount, rl.unit_price, v_uah, (v_new_mode = 2),
                       (v_uah AND df.total_matches AND df.cost_lines_ok AND v_extras_ok),
                       (v_uah AND df.total_matches AND df.receipt_lines_ok),
                       NEW.native_partner_id, NEW.partner_ref, v_partner_key, NEW.partner_title, v_raw_partner_title
                FROM raw_lines rl
                CROSS JOIN doc_flags df
                ON CONFLICT (document_id, position) DO UPDATE SET
                    doc_number = EXCLUDED.doc_number,
                    day = EXCLUDED.day,
                    source_account = EXCLUDED.source_account,
                    entity_type = EXCLUDED.entity_type,
                    kind = EXCLUDED.kind,
                    doc_status = EXCLUDED.doc_status,
                    org_key = EXCLUDED.org_key,
                    store_key = EXCLUDED.store_key,
                    product_key = EXCLUDED.product_key,
                    product_ref = EXCLUDED.product_ref,
                    external_code = EXCLUDED.external_code,
                    unit_key = EXCLUDED.unit_key,
                    doc_stamp = EXCLUDED.doc_stamp,
                    loaded = EXCLUDED.loaded,
                    qty = EXCLUDED.qty,
                    amount = EXCLUDED.amount,
                    unit_price = EXCLUDED.unit_price,
                    uah = EXCLUDED.uah,
                    cost_eligible = EXCLUDED.cost_eligible,
                    cost_ok = EXCLUDED.cost_ok,
                    receipt_ok = EXCLUDED.receipt_ok,
                    native_partner_id = EXCLUDED.native_partner_id,
                    partner_ref = EXCLUDED.partner_ref,
                    partner_key = EXCLUDED.partner_key,
                    partner_title = EXCLUDED.partner_title,
                    raw_partner_title = EXCLUDED.raw_partner_title;
            END IF;

            RETURN NULL;
        END $$;

        LOCK TABLE accounting.documents IN SHARE ROW EXCLUSIVE MODE;

        DROP TRIGGER IF EXISTS maintain_purchase_lines ON accounting.documents;
        CREATE TRIGGER maintain_purchase_lines
            AFTER INSERT OR UPDATE OF source_account, entity_type, kind, status, currency, day, total, number,
                organization_id, native_org_id, native_store_id, native_partner_id, partner_ref, partner_title, details
            ON accounting.documents
            FOR EACH ROW
            EXECUTE FUNCTION accounting.sync_document_purchase_lines();

        WITH eligible_docs AS (
            SELECT d.id, d.number, d.day, d.source_account, d.entity_type, d.kind, d.status, d.total,
                   d.native_store_id, d.native_partner_id, d.partner_ref, d.partner_title, d.details,
                   lower(coalesce(d.native_org_id::text, nullif(d.organization_id, ''), d.details#>>'{organization,external_id}')) AS org_key,
                   d.details->>'date' AS doc_stamp,
                   coalesce(d.details->>'load', '1') AS loaded,
                   (lower(coalesce(d.currency, '')) IN ('uah', '980')
                    AND coalesce(lower(d.details->>'currency_iso'), 'uah') IN ('uah', '980')) AS uah,
                   (d.details->>'extra_costs' IS NULL
                    OR d.details->>'extra_costs' IN ('[]', '{}')
                    OR coalesce(accounting.stock_number(d.details->>'extra_costs') = 0, false)) AS extras_ok,
                   coalesce(d.native_partner_id::text, nullif(d.partner_ref, ''), d.details#>>'{partner,external_id}') AS partner_key,
                   d.details#>>'{partner,title}' AS raw_partner_title,
                   accounting.purchase_line_doc_mode(d.source_account, d.entity_type, d.kind, d.status, d.details) AS doc_mode
            FROM accounting.documents d
            WHERE accounting.purchase_line_doc_mode(d.source_account, d.entity_type, d.kind, d.status, d.details) > 0
              AND jsonb_typeof(d.details->'products') = 'array'
        ),
        expanded AS (
            SELECT d.id AS document_id, t.pos::int AS position,
                   d.number AS doc_number, d.day, d.source_account, d.entity_type, d.kind, d.status AS doc_status,
                   d.org_key,
                   lower(coalesce(nullif(t.l#>>'{store,external_id}', ''), nullif(t.l#>>'{store,id}', ''), d.native_store_id::text)) AS store_key,
                   CASE
                       WHEN nullif(t.l#>>'{product,id}', '') IS NOT NULL THEN 'id:' || lower(t.l#>>'{product,id}')
                       ELSE 'code:' || lower(t.l#>>'{product,code}')
                   END AS product_key,
                   lower(t.l#>>'{product,id}') AS product_ref,
                   lower(t.l#>>'{product,code}') AS external_code,
                   lower(coalesce(
                       nullif(t.l#>>'{product,unit,external_id}', ''),
                       nullif(t.l#>>'{product,unit,id}', ''),
                       nullif(t.l#>>'{product,unit,title}', ''),
                       CASE WHEN jsonb_typeof(t.l#>'{product,unit}') IN ('number', 'string') THEN t.l#>>'{product,unit}' END,
                       CASE WHEN d.source_account = 'polivalko-native' THEN 'catalog-base' END
                   )) AS unit_key,
                   d.doc_stamp, d.loaded,
                   accounting.stock_number(t.l->>'quantity') AS qty,
                   accounting.stock_number(t.l->>'total') AS amount,
                   accounting.stock_number(t.l->>'price') AS unit_price,
                   d.total, d.uah, d.extras_ok, (d.doc_mode = 2) AS cost_eligible,
                   d.native_partner_id, d.partner_ref, d.partner_key, d.partner_title, d.raw_partner_title
            FROM eligible_docs d
            CROSS JOIN LATERAL jsonb_array_elements(d.details->'products') WITH ORDINALITY AS t(l, pos)
        ),
        checked AS (
            SELECT e.*,
                   coalesce(
                       e.uah
                       AND round(sum(e.amount) OVER doc, 2) = round(e.total, 2)
                       AND bool_and(e.qty IS NOT NULL AND e.qty > 0 AND e.amount IS NOT NULL AND e.amount > 0) OVER doc
                       AND e.extras_ok,
                       false
                   ) AS cost_ok,
                   coalesce(
                       e.uah
                       AND round(sum(e.amount) OVER doc, 2) = round(e.total, 2)
                       AND bool_and(e.qty IS NOT NULL AND e.qty > 0 AND e.amount IS NOT NULL AND e.amount >= 0) OVER doc,
                       false
                   ) AS receipt_ok
            FROM expanded e
            WINDOW doc AS (PARTITION BY e.document_id)
        )
        INSERT INTO accounting.purchase_lines (
            document_id, position, doc_number, day, source_account, entity_type, kind, doc_status,
            org_key, store_key, product_key, product_ref, external_code, unit_key,
            doc_stamp, loaded, qty, amount, unit_price, uah, cost_eligible, cost_ok, receipt_ok,
            native_partner_id, partner_ref, partner_key, partner_title, raw_partner_title
        )
        SELECT document_id, position, doc_number, day, source_account, entity_type, kind, doc_status,
               org_key, store_key, product_key, product_ref, external_code, unit_key,
               doc_stamp, loaded, qty, amount, unit_price, uah, cost_eligible, cost_ok, receipt_ok,
               native_partner_id, partner_ref, partner_key, partner_title, raw_partner_title
        FROM checked
        ON CONFLICT (document_id, position) DO UPDATE SET
            doc_number = EXCLUDED.doc_number,
            day = EXCLUDED.day,
            source_account = EXCLUDED.source_account,
            entity_type = EXCLUDED.entity_type,
            kind = EXCLUDED.kind,
            doc_status = EXCLUDED.doc_status,
            org_key = EXCLUDED.org_key,
            store_key = EXCLUDED.store_key,
            product_key = EXCLUDED.product_key,
            product_ref = EXCLUDED.product_ref,
            external_code = EXCLUDED.external_code,
            unit_key = EXCLUDED.unit_key,
            doc_stamp = EXCLUDED.doc_stamp,
            loaded = EXCLUDED.loaded,
            qty = EXCLUDED.qty,
            amount = EXCLUDED.amount,
            unit_price = EXCLUDED.unit_price,
            uah = EXCLUDED.uah,
            cost_eligible = EXCLUDED.cost_eligible,
            cost_ok = EXCLUDED.cost_ok,
            receipt_ok = EXCLUDED.receipt_ok,
            native_partner_id = EXCLUDED.native_partner_id,
            partner_ref = EXCLUDED.partner_ref,
            partner_key = EXCLUDED.partner_key,
            partner_title = EXCLUDED.partner_title,
            raw_partner_title = EXCLUDED.raw_partner_title;

        CREATE OR REPLACE VIEW accounting.document_register AS
        SELECT d.id, d.entity_type, d.kind, d.number, d.day, d.status, d.source_account, d.source_id,
               d.organization, d.organization_id, coalesce(card.title, d.partner_title) AS partner_title, d.partner_ref,
               coalesce(d.native_partner_id, p.id) AS partner_id, d.agreement,
               d.currency, d.total::text AS amount, d.parent_ref, d.parent_kind
        FROM accounting.documents d
        LEFT JOIN LATERAL (
            SELECT (array_agg(coalesce(p.merged_into, p.id)))[1] AS id
            FROM accounting.partners p
            WHERE p.source_account = d.source_account
              AND lower(p.source_id) = lower(d.partner_ref)
            HAVING count(*) = 1
        ) p ON d.native_partner_id IS NULL AND d.partner_ref IS NOT NULL
        LEFT JOIN accounting.partners card ON card.id = coalesce(d.native_partner_id, p.id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE OR REPLACE VIEW accounting.document_register AS
        SELECT d.id, d.entity_type, d.kind, d.number, d.day, d.status, d.source_account, d.source_id,
               d.organization, d.organization_id, coalesce(card.title, d.partner_title) AS partner_title, d.partner_ref,
               coalesce(d.native_partner_id, p.id) AS partner_id, d.agreement,
               d.currency, d.total::text AS amount, d.parent_ref, d.parent_kind
        FROM accounting.documents d
        LEFT JOIN LATERAL (
            SELECT (array_agg(coalesce(p.merged_into, p.id)))[1] AS id
            FROM accounting.partners p
            WHERE p.source_account = d.source_account
              AND lower(p.source_id) = lower(d.partner_ref)
            HAVING count(*) = 1
        ) p ON true
        LEFT JOIN accounting.partners card ON card.id = coalesce(d.native_partner_id, p.id);

        DROP TRIGGER IF EXISTS maintain_purchase_lines ON accounting.documents;
        DROP FUNCTION IF EXISTS accounting.sync_document_purchase_lines();
        DROP FUNCTION IF EXISTS accounting.purchase_line_doc_mode(text, text, text, text, jsonb);
        DROP INDEX IF EXISTS accounting.ix_partners_source_lower_id;
        DROP TABLE IF EXISTS accounting.purchase_lines;
        """);
}
