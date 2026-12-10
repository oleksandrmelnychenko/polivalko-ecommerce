using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261210160000_UnifiedAccountingLedger")]
public sealed class UnifiedAccountingLedger : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- =====================================================================
        -- 0. Canonical helper functions (zero source branching in app queries)
        -- =====================================================================
        CREATE OR REPLACE FUNCTION accounting.is_uuid_text(p_val text)
        RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
            SELECT p_val IS NOT NULL
               AND length(p_val) = 36
               AND p_val ~ '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$';
        $$;

        CREATE OR REPLACE FUNCTION accounting.extract_parent_ref(
            p_parent_ref text,
            p_details jsonb
        ) RETURNS text LANGUAGE sql IMMUTABLE AS $$
            SELECT coalesce(
                nullif(btrim(p_parent_ref), ''),
                CASE jsonb_typeof(p_details->'parent_document')
                    WHEN 'string' THEN nullif(btrim(p_details->>'parent_document'), '')
                    WHEN 'number' THEN p_details->>'parent_document'
                    WHEN 'object' THEN nullif(coalesce(
                        nullif(btrim(p_details->'parent_document'->>'external_id'), ''),
                        btrim(p_details->'parent_document'->>'id')
                    ), '')
                END
            );
        $$;

        CREATE OR REPLACE FUNCTION accounting.normalize_currency(
            p_cur text,
            p_raw_cur text
        ) RETURNS text LANGUAGE sql IMMUTABLE AS $$
            SELECT CASE lower(btrim(coalesce(nullif(p_cur, ''), nullif(p_raw_cur, ''), 'uah')))
                WHEN '' THEN 'UAH'
                WHEN '0' THEN 'UAH'
                WHEN '980' THEN 'UAH'
                WHEN 'uah' THEN 'UAH'
                WHEN '840' THEN 'USD'
                WHEN '978' THEN 'EUR'
                ELSE upper(btrim(coalesce(nullif(p_cur, ''), p_raw_cur)))
            END;
        $$;

        CREATE OR REPLACE FUNCTION accounting.parse_doc_timestamp(
            p_raw text,
            p_day date
        ) RETURNS timestamptz LANGUAGE plpgsql STABLE AS $$
        DECLARE
            v_trimmed text;
        BEGIN
            v_trimmed := nullif(btrim(coalesce(p_raw, '')), '');
            IF v_trimmed IS NOT NULL THEN
                IF v_trimmed ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}.*([zZ]|[+-][0-9]{2}(:?[0-9]{2})?)$' THEN
                    RETURN v_trimmed::timestamptz;
                ELSIF v_trimmed ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}' THEN
                    RETURN (replace(v_trimmed, 'T', ' '))::timestamp AT TIME ZONE 'Europe/Kyiv';
                END IF;
            END IF;
            RETURN p_day::timestamp AT TIME ZONE 'Europe/Kyiv';
        EXCEPTION WHEN others THEN
            RETURN p_day::timestamp AT TIME ZONE 'Europe/Kyiv';
        END $$;

        CREATE OR REPLACE FUNCTION accounting.classify_sales_document(
            p_source_account text,
            p_entity_type text,
            p_kind text,
            p_status text,
            p_day date,
            p_total numeric,
            p_details jsonb,
            OUT doc_kind text,
            OUT channel text
        ) LANGUAGE plpgsql IMMUTABLE AS $$
        DECLARE
            v_status text;
            v_raw_status text;
            v_req_status text;
            v_eff_status text;
            v_kind text;
            v_raw_type text;
            v_eff_kind text;
            v_origin text;
        BEGIN
            doc_kind := NULL;
            channel := NULL;

            IF p_day IS NULL OR p_total IS NULL OR abs(p_total) = 0 THEN
                RETURN;
            END IF;

            IF p_entity_type NOT IN ('invoice', 'receipt', 'customerReturn') THEN
                RETURN;
            END IF;

            v_status := lower(btrim(coalesce(p_status, '')));
            v_kind := lower(btrim(coalesce(p_kind, '')));
            v_origin := lower(btrim(coalesce(p_details->>'origin', '')));

            IF p_source_account = 'polivalko-native' THEN
                IF v_status <> 'posted' THEN
                    RETURN;
                END IF;

                IF p_entity_type = 'invoice' AND v_kind = 'out' THEN
                    doc_kind := 'sale';
                    channel := CASE WHEN v_origin = 'pos' THEN 'pos' ELSE 'wholesale' END;
                ELSIF p_entity_type = 'customerReturn' AND v_kind = 'customerreturn' THEN
                    doc_kind := 'return';
                    channel := CASE WHEN v_origin = 'pos' THEN 'pos' ELSE 'wholesale' END;
                ELSIF p_entity_type = 'receipt' AND v_kind IN (
                    '', 'out', 'sale', '6', 'cash', 'receipt', 'salereceipt', 'salebyreceipt',
                    'продаж по чеку', 'продажа по чеку', 'продажпочеку', 'продажапочеку'
                ) AND p_total > 0 THEN
                    doc_kind := 'sale';
                    channel := 'pos';
                END IF;
                RETURN;
            END IF;

            -- External/imported operational documents (normalized identically regardless of source)
            v_raw_status := lower(btrim(coalesce(nullif(p_details->'raw'->>'status', ''), p_details->>'status', '')));
            v_req_status := lower(btrim(coalesce(p_details->>'requestedStatus', '')));
            v_eff_status := coalesce(nullif(v_status, ''), nullif(v_raw_status, ''), nullif(v_req_status, ''), '');

            IF v_status IN ('inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                            'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка')
               OR v_raw_status IN ('inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                                   'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка')
               OR v_req_status IN ('inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                                   'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка')
               OR v_eff_status NOT IN ('active', 'posted', 'активний', 'активна') THEN
                RETURN;
            END IF;

            v_raw_type := lower(btrim(coalesce(nullif(p_details->'raw'->>'type', ''), p_details->>'type', '')));
            v_eff_kind := coalesce(nullif(v_kind, ''), v_raw_type, '');

            IF p_entity_type = 'receipt' AND p_total > 0 THEN
                doc_kind := 'sale';
                channel := 'pos';
            ELSIF p_entity_type = 'customerReturn' THEN
                doc_kind := 'return';
                channel := 'pos';
            ELSIF p_entity_type = 'invoice' AND (
                v_eff_kind IN ('out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                               'видаткова накладна', 'видаткованакладна')
                OR lower(btrim(coalesce(p_details->>'providerTypeCode', ''))) = '3'
            ) THEN
                doc_kind := 'sale';
                channel := 'wholesale';
            END IF;
        END $$;

        -- =====================================================================
        -- 1. Unified Sales & POS Ledger (sales_ledger + sales_ledger_lines + views)
        -- =====================================================================
        CREATE TABLE IF NOT EXISTS accounting.sales_ledger (
            document_id uuid PRIMARY KEY REFERENCES accounting.documents(id) ON DELETE CASCADE,
            source_account text NOT NULL,
            source_id text NOT NULL,
            entity_type text NOT NULL,
            doc_kind text NOT NULL CHECK (doc_kind IN ('sale', 'return')),
            channel text NOT NULL CHECK (channel IN ('pos', 'wholesale')),
            number text NOT NULL,
            day date NOT NULL,
            occurred_at timestamptz NOT NULL,
            currency text NOT NULL,
            is_uah boolean NOT NULL,
            counts_in_revenue boolean NOT NULL DEFAULT true,
            org_id uuid NULL,
            org_src text NULL,
            organization text NULL,
            store_id uuid NULL,
            store_ids text[] NOT NULL DEFAULT ARRAY[]::text[],
            partner_id uuid NULL,
            partner_ref_lower text NULL,
            partner_key text NULL,
            partner_title text NULL,
            parent_document_id uuid NULL,
            parent_ref text NULL,
            parent_ref_lower text NULL,
            linked_order_id uuid NULL,
            order_number text NULL,
            shift_id uuid NULL,
            register_id uuid NULL,
            issue_fiscal_receipt boolean NOT NULL DEFAULT false,
            fiscal_code text NULL,
            fiscal_receipt_json text NULL,
            fiscal_error text NULL,
            subtotal numeric(18,2) NOT NULL DEFAULT 0,
            discount_percent numeric(7,2) NOT NULL DEFAULT 0,
            discount_amount numeric(18,2) NOT NULL DEFAULT 0,
            total numeric(18,2) NOT NULL DEFAULT 0,
            cash_amount numeric(18,2) NOT NULL DEFAULT 0,
            card_amount numeric(18,2) NOT NULL DEFAULT 0,
            debt_amount numeric(18,2) NOT NULL DEFAULT 0,
            debt_offset_amount numeric(18,2) NOT NULL DEFAULT 0,
            gift_certificate_code text NULL,
            gift_certificate_amount numeric(18,2) NOT NULL DEFAULT 0,
            reason text NULL,
            products_search_text text NOT NULL DEFAULT ''
        );

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_pos_recent
            ON accounting.sales_ledger (channel, doc_kind, occurred_at DESC, day DESC, document_id DESC);

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_org_channel_day
            ON accounting.sales_ledger (org_id, channel, day DESC, occurred_at DESC)
            WHERE org_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_org_shift
            ON accounting.sales_ledger (org_id, shift_id)
            WHERE shift_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_parent_doc
            ON accounting.sales_ledger (parent_document_id)
            WHERE parent_document_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_parent_ref_unresolved
            ON accounting.sales_ledger (source_account, parent_ref_lower)
            WHERE parent_ref_lower IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_linked_order
            ON accounting.sales_ledger (linked_order_id)
            WHERE linked_order_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_revenue_day
            ON accounting.sales_ledger (day, channel, doc_kind)
            WHERE counts_in_revenue AND is_uah;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_unresolved_org
            ON accounting.sales_ledger (source_account, org_src)
            WHERE org_id IS NULL AND org_src IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_unresolved_partner
            ON accounting.sales_ledger (source_account, partner_ref_lower)
            WHERE partner_id IS NULL AND partner_ref_lower IS NOT NULL;

        CREATE TABLE IF NOT EXISTS accounting.sales_ledger_lines (
            document_id uuid NOT NULL REFERENCES accounting.sales_ledger(document_id) ON DELETE CASCADE,
            position integer NOT NULL,
            day date NOT NULL,
            doc_kind text NOT NULL,
            channel text NOT NULL,
            counts_in_revenue boolean NOT NULL,
            is_uah boolean NOT NULL,
            linked_order_id uuid NULL,
            product_id uuid NULL,
            fallback_product_id uuid NOT NULL,
            product_code text NULL,
            product_sku text NOT NULL DEFAULT '',
            product_name text NOT NULL DEFAULT 'Товар',
            quantity numeric(18,3) NOT NULL DEFAULT 0,
            price numeric(18,2) NOT NULL DEFAULT 0,
            list_price numeric(18,2) NOT NULL DEFAULT 0,
            discount_total numeric(18,2) NOT NULL DEFAULT 0,
            line_total numeric(18,2) NOT NULL DEFAULT 0,
            unit_key text NULL,
            is_native_unit boolean NOT NULL DEFAULT false,
            PRIMARY KEY (document_id, position)
        );

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_lines_channel_day_product
            ON accounting.sales_ledger_lines (channel, doc_kind, day, product_id)
            WHERE product_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_lines_rev_day_product
            ON accounting.sales_ledger_lines (day, product_id)
            WHERE counts_in_revenue AND is_uah AND doc_kind = 'sale' AND product_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_sales_ledger_lines_unresolved_code
            ON accounting.sales_ledger_lines (lower(product_code))
            WHERE product_id IS NULL AND product_code IS NOT NULL;

        CREATE OR REPLACE FUNCTION accounting.sync_sales_ledger()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_doc_kind text;
            v_channel text;
            v_old_doc_kind text;
            v_old_channel text;
            v_is_native boolean;
            v_is_native_pos boolean;
            v_raw_cur text;
            v_currency text;
            v_is_uah boolean;
            v_parent_ref text;
            v_parent_ref_lower text;
            v_parent_doc_id uuid;
            v_counts_in_revenue boolean := true;
            v_org_src text;
            v_org_id uuid;
            v_store_id uuid;
            v_store_ids text[];
            v_partner_ref_lower text;
            v_partner_id uuid;
            v_partner_key text;
            v_total numeric(18,2);
            v_subtotal numeric(18,2);
            v_discount_percent numeric(7,2) := 0;
            v_discount_amount numeric(18,2) := 0;
            v_cash_amount numeric(18,2) := 0;
            v_card_amount numeric(18,2) := 0;
            v_debt_amount numeric(18,2) := 0;
            v_debt_offset_amount numeric(18,2) := 0;
            v_gift_cert_code text := NULL;
            v_gift_cert_amount numeric(18,2) := 0;
            v_shift_id uuid := NULL;
            v_register_id uuid := NULL;
            v_issue_fiscal boolean := false;
            v_fiscal_code text := NULL;
            v_fiscal_receipt_json text := NULL;
            v_fiscal_error text := NULL;
            v_order_number text := NULL;
            v_linked_order_id uuid := NULL;
            v_reason text := NULL;
            v_occurred_at timestamptz;
            v_pay_type text;
            v_products_search text := '';
            v_number text;
        BEGIN
            IF TG_OP IN ('UPDATE', 'DELETE') THEN
                SELECT c.doc_kind, c.channel
                INTO v_old_doc_kind, v_old_channel
                FROM accounting.classify_sales_document(
                    OLD.source_account, OLD.entity_type, OLD.kind, OLD.status, OLD.day, OLD.total, OLD.details
                ) c;
            END IF;

            IF TG_OP = 'DELETE' THEN
                -- Cascade already removes OLD from sales_ledger; maintain links & receipt dedup on parent deletion.
                IF v_old_doc_kind = 'sale' THEN
                    UPDATE accounting.sales_ledger
                    SET parent_document_id = NULL
                    WHERE parent_document_id = OLD.id;

                    IF OLD.entity_type = 'invoice' AND OLD.source_account <> 'polivalko-native' THEN
                        UPDATE accounting.sales_ledger sl
                        SET counts_in_revenue = NOT EXISTS (
                            SELECT 1
                            FROM accounting.sales_ledger inv
                            WHERE inv.source_account = sl.source_account
                              AND lower(inv.source_id) = sl.parent_ref_lower
                              AND inv.entity_type = 'invoice'
                              AND inv.doc_kind = 'sale'
                        )
                        WHERE sl.source_account = OLD.source_account
                          AND sl.entity_type = 'receipt'
                          AND sl.parent_ref_lower = lower(OLD.source_id);

                        UPDATE accounting.sales_ledger_lines sll
                        SET counts_in_revenue = sl.counts_in_revenue
                        FROM accounting.sales_ledger sl
                        WHERE sll.document_id = sl.document_id
                          AND sl.source_account = OLD.source_account
                          AND sl.entity_type = 'receipt'
                          AND sl.parent_ref_lower = lower(OLD.source_id)
                          AND sll.counts_in_revenue IS DISTINCT FROM sl.counts_in_revenue;
                    END IF;
                END IF;
                RETURN NULL;
            END IF;

            SELECT c.doc_kind, c.channel
            INTO v_doc_kind, v_channel
            FROM accounting.classify_sales_document(
                NEW.source_account, NEW.entity_type, NEW.kind, NEW.status, NEW.day, NEW.total, NEW.details
            ) c;

            IF v_doc_kind IS NULL THEN
                IF TG_OP = 'UPDATE' AND v_old_doc_kind IS NOT NULL THEN
                    DELETE FROM accounting.sales_ledger WHERE document_id = OLD.id;

                    IF v_old_doc_kind = 'sale' THEN
                        UPDATE accounting.sales_ledger
                        SET parent_document_id = NULL
                        WHERE parent_document_id = OLD.id;

                        IF OLD.entity_type = 'invoice' AND OLD.source_account <> 'polivalko-native' THEN
                            UPDATE accounting.sales_ledger sl
                            SET counts_in_revenue = NOT EXISTS (
                                SELECT 1
                                FROM accounting.sales_ledger inv
                                WHERE inv.source_account = sl.source_account
                                  AND lower(inv.source_id) = sl.parent_ref_lower
                                  AND inv.entity_type = 'invoice'
                                  AND inv.doc_kind = 'sale'
                            )
                            WHERE sl.source_account = OLD.source_account
                              AND sl.entity_type = 'receipt'
                              AND sl.parent_ref_lower = lower(OLD.source_id);

                            UPDATE accounting.sales_ledger_lines sll
                            SET counts_in_revenue = sl.counts_in_revenue
                            FROM accounting.sales_ledger sl
                            WHERE sll.document_id = sl.document_id
                              AND sl.source_account = OLD.source_account
                              AND sl.entity_type = 'receipt'
                              AND sl.parent_ref_lower = lower(OLD.source_id)
                              AND sll.counts_in_revenue IS DISTINCT FROM sl.counts_in_revenue;
                        END IF;
                    END IF;
                END IF;
                RETURN NULL;
            END IF;

            v_is_native := (NEW.source_account = 'polivalko-native');
            v_is_native_pos := v_is_native AND lower(btrim(coalesce(NEW.details->>'origin', ''))) = 'pos';
            v_number := coalesce(nullif(btrim(NEW.number), ''), NEW.source_id);

            v_raw_cur := coalesce(nullif(NEW.details->'raw'->>'currency_iso', ''), NEW.details->>'currency_iso');
            v_currency := accounting.normalize_currency(NEW.currency, v_raw_cur);
            v_is_uah := lower(btrim(coalesce(NEW.currency, ''))) IN ('', '0', 'uah', '980')
                    AND lower(btrim(coalesce(v_raw_cur, ''))) IN ('', '0', 'uah', '980');

            v_parent_ref := accounting.extract_parent_ref(NEW.parent_ref, NEW.details);
            v_parent_ref_lower := lower(v_parent_ref);

            -- Parent sale link for customer returns
            IF v_doc_kind = 'return' AND v_parent_ref_lower IS NOT NULL THEN
                IF v_is_native AND accounting.is_uuid_text(v_parent_ref) THEN
                    v_parent_doc_id := v_parent_ref::uuid;
                ELSE
                    SELECT d.id INTO v_parent_doc_id
                    FROM accounting.documents d
                    WHERE d.source_account = NEW.source_account
                      AND lower(d.source_id) = v_parent_ref_lower
                      AND d.entity_type IN ('receipt', 'invoice')
                    ORDER BY (d.entity_type = 'receipt') DESC, d.id
                    LIMIT 1;
                END IF;
            END IF;

            -- External receipt deduplication when backed by an active outgoing invoice
            IF NOT v_is_native AND NEW.entity_type = 'receipt' AND v_parent_ref_lower IS NOT NULL THEN
                v_counts_in_revenue := NOT EXISTS (
                    SELECT 1
                    FROM accounting.documents i
                    WHERE i.source_account = NEW.source_account
                      AND lower(i.source_id) = v_parent_ref_lower
                      AND i.entity_type = 'invoice'
                      AND lower(btrim(coalesce(nullif(i.kind, ''), i.details->'raw'->>'type', i.details->>'type', ''))) IN (
                          'out', '3', 'sale', 'salesinvoice', 'outgoinginvoice',
                          'видаткова накладна', 'видаткованакладна'
                      )
                      AND lower(btrim(coalesce(nullif(btrim(i.status), ''), i.details->'raw'->>'status', i.details->>'status', ''))) IN (
                          'active', 'posted', 'активний', 'активна'
                      )
                      AND lower(btrim(coalesce(i.status, ''))) NOT IN (
                          'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                          'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                      )
                      AND lower(btrim(coalesce(i.details->'raw'->>'status', i.details->>'status', ''))) NOT IN (
                          'inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                          'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка'
                      )
                );
            END IF;

            -- Resolve canonical org, store, partner IDs
            v_org_src := lower(nullif(btrim(coalesce(nullif(NEW.organization_id, ''), NEW.details->'organization'->>'external_id')), ''));
            IF NEW.native_org_id IS NOT NULL THEN
                v_org_id := NEW.native_org_id;
            ELSIF v_org_src IS NOT NULL THEN
                SELECT r.id INTO v_org_id
                FROM accounting.references r
                WHERE r.kind = 'organization'
                  AND r.source_account = NEW.source_account
                  AND r.source_id IS NOT NULL
                  AND lower(r.source_id) = v_org_src
                LIMIT 1;
            END IF;

            v_store_ids := coalesce(NEW.store_ids, ARRAY[]::text[]);
            IF NEW.native_store_id IS NOT NULL THEN
                v_store_id := NEW.native_store_id;
            ELSIF cardinality(v_store_ids) > 0 THEN
                SELECT sr.id INTO v_store_id
                FROM accounting.references sr
                WHERE sr.kind = 'store'
                  AND sr.source_account = NEW.source_account
                  AND sr.source_id IS NOT NULL
                  AND EXISTS (SELECT 1 FROM unnest(v_store_ids) sid WHERE lower(sid) = lower(sr.source_id))
                ORDER BY sr.title, sr.id
                LIMIT 1;
            END IF;

            v_partner_ref_lower := lower(nullif(btrim(NEW.partner_ref), ''));
            IF NEW.native_partner_id IS NOT NULL THEN
                SELECT coalesce(p.merged_into, p.id) INTO v_partner_id
                FROM accounting.partners p
                WHERE p.id = NEW.native_partner_id;
                v_partner_id := coalesce(v_partner_id, NEW.native_partner_id);
            ELSIF v_partner_ref_lower IS NOT NULL THEN
                SELECT coalesce(p.merged_into, p.id) INTO v_partner_id
                FROM accounting.partners p
                WHERE p.source_account = NEW.source_account
                  AND p.source_id IS NOT NULL
                  AND lower(p.source_id) = v_partner_ref_lower
                LIMIT 1;
            END IF;
            v_partner_key := coalesce(NEW.native_partner_id::text, v_partner_ref_lower);

            -- Normalize money, payment splits, fiscal & shift metadata
            v_total := round(abs(NEW.total), 2);
            v_subtotal := v_total;

            IF v_is_native_pos THEN
                v_cash_amount := round(coalesce(accounting.stock_number(NEW.details->'pos'->>'cashAmount'), 0), 2);
                v_card_amount := round(coalesce(accounting.stock_number(NEW.details->'pos'->>'cardAmount'), 0), 2);
                v_debt_amount := round(coalesce(accounting.stock_number(NEW.details->'pos'->>'debtAmount'), 0), 2);
                v_debt_offset_amount := round(coalesce(accounting.stock_number(NEW.details->'pos'->>'debtOffsetAmount'), 0), 2);
                v_gift_cert_code := nullif(btrim(NEW.details->'pos'->>'giftCertificateCode'), '');
                v_gift_cert_amount := round(coalesce(accounting.stock_number(NEW.details->'pos'->>'giftCertificateAmount'), 0), 2);
                v_discount_amount := round(coalesce(accounting.stock_number(NEW.details->'pos'->>'discountAmount'), 0), 2);
                v_discount_percent := round(coalesce(accounting.stock_number(NEW.details->'pos'->>'discountPercent'), 0), 2);
                v_subtotal := round(coalesce(nullif(accounting.stock_number(NEW.details->'pos'->>'subtotal'), 0), v_total), 2);
                IF accounting.is_uuid_text(NEW.details->'pos'->>'shiftId') THEN
                    v_shift_id := (NEW.details->'pos'->>'shiftId')::uuid;
                END IF;
                IF accounting.is_uuid_text(NEW.details->'pos'->>'registerId') THEN
                    v_register_id := (NEW.details->'pos'->>'registerId')::uuid;
                END IF;
                v_issue_fiscal := coalesce((NEW.details->'pos'->>'issueFiscalReceipt')::boolean, false);
                v_order_number := nullif(btrim(NEW.details->'pos'->>'orderNumber'), '');
                IF accounting.is_uuid_text(NEW.details->'pos'->>'orderId') THEN
                    v_linked_order_id := (NEW.details->'pos'->>'orderId')::uuid;
                END IF;
                v_reason := nullif(btrim(NEW.details->'pos'->>'reason'), '');
                v_fiscal_code := nullif(btrim(NEW.details->'fiscalReceipt'->>'fiscalCode'), '');
                IF jsonb_typeof(NEW.details->'fiscalReceipt') = 'object' THEN
                    v_fiscal_receipt_json := (NEW.details->'fiscalReceipt')::text;
                END IF;
                v_fiscal_error := nullif(btrim(NEW.details->>'fiscalError'), '');
                v_occurred_at := accounting.parse_doc_timestamp(NEW.details->'pos'->>'createdAt', NEW.day);
            ELSIF v_is_native THEN
                v_occurred_at := accounting.parse_doc_timestamp(NEW.details->>'date', NEW.day);
            ELSE
                v_pay_type := lower(btrim(coalesce(NEW.details->>'payment_type', 'cash')));
                IF NEW.entity_type = 'receipt' THEN
                    IF v_pay_type = 'cashless' THEN
                        v_cash_amount := 0;
                        v_card_amount := v_total;
                    ELSIF v_pay_type = 'mixed' THEN
                        v_card_amount := round(least(v_total, greatest(0::numeric, coalesce(accounting.stock_number(NEW.details->>'cashless'), 0))), 2);
                        v_cash_amount := round(greatest(0::numeric, v_total - v_card_amount), 2);
                    ELSE
                        v_cash_amount := v_total;
                        v_card_amount := 0;
                    END IF;

                    IF jsonb_typeof(NEW.details->'products') = 'array' THEN
                        SELECT round(coalesce(sum(abs(coalesce(accounting.stock_number(item->>'discount_total'), 0))), 0), 2)
                        INTO v_discount_amount
                        FROM jsonb_array_elements(NEW.details->'products') AS item;
                    END IF;
                    v_subtotal := round(v_total + v_discount_amount, 2);
                    IF v_subtotal > 0 AND v_discount_amount > 0 THEN
                        v_discount_percent := round(v_discount_amount / v_subtotal * 100.0, 2);
                    END IF;
                ELSIF NEW.entity_type = 'customerReturn' THEN
                    IF v_pay_type = 'cashless' THEN
                        v_cash_amount := 0;
                        v_card_amount := v_total;
                    ELSE
                        v_cash_amount := v_total;
                        v_card_amount := 0;
                    END IF;
                END IF;

                v_reason := coalesce(nullif(btrim(NEW.details->>'note'), ''), nullif(btrim(NEW.details->>'comment'), ''));
                v_occurred_at := accounting.parse_doc_timestamp(NEW.details->>'date', NEW.day);
            END IF;

            IF jsonb_typeof(NEW.details->'products') = 'array' THEN
                SELECT coalesce(string_agg(
                    concat_ws(' ',
                        nullif(btrim(item->'product'->>'title'), ''),
                        nullif(btrim(item->'product'->>'sku'), ''),
                        nullif(btrim(item->'product'->>'code'), '')
                    ), ' '), '')
                INTO v_products_search
                FROM jsonb_array_elements(NEW.details->'products') AS item
                WHERE jsonb_typeof(item->'product') = 'object';
            END IF;

            INSERT INTO accounting.sales_ledger (
                document_id, source_account, source_id, entity_type, doc_kind, channel, number, day, occurred_at,
                currency, is_uah, counts_in_revenue,
                org_id, org_src, organization, store_id, store_ids,
                partner_id, partner_ref_lower, partner_key, partner_title,
                parent_document_id, parent_ref, parent_ref_lower,
                linked_order_id, order_number, shift_id, register_id,
                issue_fiscal_receipt, fiscal_code, fiscal_receipt_json, fiscal_error,
                subtotal, discount_percent, discount_amount, total,
                cash_amount, card_amount, debt_amount, debt_offset_amount,
                gift_certificate_code, gift_certificate_amount, reason, products_search_text
            ) VALUES (
                NEW.id, NEW.source_account, NEW.source_id, NEW.entity_type, v_doc_kind, v_channel, v_number, NEW.day, v_occurred_at,
                v_currency, v_is_uah, v_counts_in_revenue,
                v_org_id, v_org_src, nullif(btrim(NEW.organization), ''), v_store_id, v_store_ids,
                v_partner_id, v_partner_ref_lower, v_partner_key, nullif(btrim(NEW.partner_title), ''),
                v_parent_doc_id, v_parent_ref, v_parent_ref_lower,
                v_linked_order_id, v_order_number, v_shift_id, v_register_id,
                v_issue_fiscal, v_fiscal_code, v_fiscal_receipt_json, v_fiscal_error,
                v_subtotal, v_discount_percent, v_discount_amount, v_total,
                v_cash_amount, v_card_amount, v_debt_amount, v_debt_offset_amount,
                v_gift_cert_code, v_gift_cert_amount, v_reason, v_products_search
            )
            ON CONFLICT (document_id) DO UPDATE SET
                source_account = EXCLUDED.source_account,
                source_id = EXCLUDED.source_id,
                entity_type = EXCLUDED.entity_type,
                doc_kind = EXCLUDED.doc_kind,
                channel = EXCLUDED.channel,
                number = EXCLUDED.number,
                day = EXCLUDED.day,
                occurred_at = EXCLUDED.occurred_at,
                currency = EXCLUDED.currency,
                is_uah = EXCLUDED.is_uah,
                counts_in_revenue = EXCLUDED.counts_in_revenue,
                org_id = EXCLUDED.org_id,
                org_src = EXCLUDED.org_src,
                organization = EXCLUDED.organization,
                store_id = EXCLUDED.store_id,
                store_ids = EXCLUDED.store_ids,
                partner_id = EXCLUDED.partner_id,
                partner_ref_lower = EXCLUDED.partner_ref_lower,
                partner_key = EXCLUDED.partner_key,
                partner_title = EXCLUDED.partner_title,
                parent_document_id = EXCLUDED.parent_document_id,
                parent_ref = EXCLUDED.parent_ref,
                parent_ref_lower = EXCLUDED.parent_ref_lower,
                linked_order_id = EXCLUDED.linked_order_id,
                order_number = EXCLUDED.order_number,
                shift_id = EXCLUDED.shift_id,
                register_id = EXCLUDED.register_id,
                issue_fiscal_receipt = EXCLUDED.issue_fiscal_receipt,
                fiscal_code = EXCLUDED.fiscal_code,
                fiscal_receipt_json = EXCLUDED.fiscal_receipt_json,
                fiscal_error = EXCLUDED.fiscal_error,
                subtotal = EXCLUDED.subtotal,
                discount_percent = EXCLUDED.discount_percent,
                discount_amount = EXCLUDED.discount_amount,
                total = EXCLUDED.total,
                cash_amount = EXCLUDED.cash_amount,
                card_amount = EXCLUDED.card_amount,
                debt_amount = EXCLUDED.debt_amount,
                debt_offset_amount = EXCLUDED.debt_offset_amount,
                gift_certificate_code = EXCLUDED.gift_certificate_code,
                gift_certificate_amount = EXCLUDED.gift_certificate_amount,
                reason = EXCLUDED.reason,
                products_search_text = EXCLUDED.products_search_text;

            -- Rebuild sales_ledger_lines for this document
            DELETE FROM accounting.sales_ledger_lines WHERE document_id = NEW.id;

            IF jsonb_typeof(NEW.details->'products') = 'array' THEN
                WITH raw_lines AS (
                    SELECT
                        t.pos::int AS position,
                        nullif(btrim(t.item->'product'->>'id'), '') AS raw_prod_id,
                        nullif(btrim(t.item->'product'->>'code'), '') AS prod_code,
                        coalesce(
                            nullif(btrim(t.item->'product'->>'sku'), ''),
                            nullif(btrim(t.item->'product'->>'code'), ''),
                            ''
                        ) AS prod_sku,
                        coalesce(nullif(btrim(t.item->'product'->>'title'), ''), 'Товар') AS prod_name,
                        abs(coalesce(accounting.stock_number(t.item->>'quantity'), 0)) AS qty,
                        abs(coalesce(accounting.stock_number(t.item->>'price'), 0)) AS raw_price,
                        abs(coalesce(accounting.stock_number(t.item->>'listPrice'), 0)) AS raw_list_price,
                        round(abs(coalesce(accounting.stock_number(t.item->>'discount_total'), 0)), 2) AS disc_total,
                        coalesce(accounting.stock_number(t.item->>'total'), 0) AS raw_total,
                        CASE trim(trailing '.' from lower(btrim(coalesce(
                            t.item->'product'->'unit'->>'title',
                            CASE WHEN jsonb_typeof(t.item->'product'->'unit') IN ('string', 'number') THEN t.item->'product'->>'unit' END,
                            ''
                        ))))
                            WHEN '2009' THEN 'шт'
                            WHEN '0301' THEN 'кг'
                            WHEN '301' THEN 'кг'
                            WHEN '0138' THEN 'л'
                            WHEN '138' THEN 'л'
                            ELSE nullif(trim(trailing '.' from lower(btrim(coalesce(
                                t.item->'product'->'unit'->>'title',
                                CASE WHEN jsonb_typeof(t.item->'product'->'unit') IN ('string', 'number') THEN t.item->'product'->>'unit' END,
                                ''
                            )))), '')
                        END AS unit_key
                    FROM jsonb_array_elements(NEW.details->'products') WITH ORDINALITY AS t(item, pos)
                    WHERE jsonb_typeof(t.item) = 'object'
                      AND jsonb_typeof(t.item->'product') = 'object'
                ),
                calc AS (
                    SELECT
                        r.*,
                        CASE
                            WHEN r.raw_total <> 0 THEN round(abs(r.raw_total), 2)
                            ELSE round(r.qty * r.raw_price, 2)
                        END AS line_total
                    FROM raw_lines r
                    WHERE NOT v_is_native OR accounting.is_uuid_text(r.raw_prod_id)
                ),
                priced AS (
                    SELECT
                        c.*,
                        CASE
                            WHEN c.raw_price > 0 THEN round(c.raw_price, 2)
                            WHEN c.qty > 0 THEN round(c.line_total / c.qty, 2)
                            ELSE 0::numeric(18,2)
                        END AS eff_price,
                        CASE
                            WHEN c.raw_list_price > 0 THEN round(c.raw_list_price, 2)
                            WHEN c.disc_total > 0 AND c.qty > 0 THEN round((c.line_total + c.disc_total) / c.qty, 2)
                            WHEN c.raw_price > 0 THEN round(c.raw_price, 2)
                            WHEN c.qty > 0 THEN round(c.line_total / c.qty, 2)
                            ELSE 0::numeric(18,2)
                        END AS list_price
                    FROM calc c
                )
                INSERT INTO accounting.sales_ledger_lines (
                    document_id, position, day, doc_kind, channel, counts_in_revenue, is_uah, linked_order_id,
                    product_id, fallback_product_id, product_code, product_sku, product_name,
                    quantity, price, list_price, discount_total, line_total, unit_key, is_native_unit
                )
                SELECT
                    NEW.id, p.position, NEW.day, v_doc_kind, v_channel, v_counts_in_revenue, v_is_uah, v_linked_order_id,
                    coalesce(
                        CASE WHEN v_is_native AND accounting.is_uuid_text(p.raw_prod_id) THEN p.raw_prod_id::uuid END,
                        cp.id
                    ) AS product_id,
                    coalesce(
                        CASE WHEN accounting.is_uuid_text(p.raw_prod_id) THEN p.raw_prod_id::uuid END,
                        md5(
                            CASE
                                WHEN p.prod_code IS NOT NULL THEN 'dntrade:code:' || lower(p.prod_code)
                                WHEN p.prod_sku <> '' THEN 'dntrade:sku:' || lower(p.prod_sku)
                                ELSE 'dntrade:line:' || NEW.id::text || ':' || (p.position - 1)::text || ':' || p.prod_name
                            END
                        )::uuid
                    ) AS fallback_product_id,
                    p.prod_code,
                    p.prod_sku,
                    p.prod_name,
                    round(p.qty, 3),
                    p.eff_price,
                    CASE WHEN p.list_price > 0 THEN p.list_price ELSE p.eff_price END,
                    p.disc_total,
                    p.line_total,
                    CASE WHEN v_is_native THEN 'catalog-base' ELSE p.unit_key END,
                    v_is_native
                FROM priced p
                LEFT JOIN LATERAL (
                    SELECT cprod.id
                    FROM catalog.products cprod
                    WHERE NOT v_is_native
                      AND (
                          (p.prod_code IS NOT NULL AND cprod.navkolo_id = 'dntrade-code:' || p.prod_code)
                          OR (p.raw_prod_id IS NOT NULL AND lower(cprod.navkolo_id) = lower(p.raw_prod_id))
                      )
                    LIMIT 1
                ) cp ON NOT v_is_native;
            END IF;

            -- Bidirectional link: attach already-inserted returns that referenced this sale,
            -- and mark already-inserted child receipts as non-revenue when an external outgoing invoice arrives.
            IF v_doc_kind = 'sale' THEN
                UPDATE accounting.sales_ledger
                SET parent_document_id = NEW.id
                WHERE parent_document_id IS NULL
                  AND doc_kind = 'return'
                  AND source_account = NEW.source_account
                  AND parent_ref_lower = lower(NEW.source_id);

                IF NOT v_is_native AND NEW.entity_type = 'invoice' THEN
                    UPDATE accounting.sales_ledger
                    SET counts_in_revenue = false
                    WHERE source_account = NEW.source_account
                      AND entity_type = 'receipt'
                      AND parent_ref_lower = lower(NEW.source_id)
                      AND counts_in_revenue;

                    UPDATE accounting.sales_ledger_lines sll
                    SET counts_in_revenue = false
                    FROM accounting.sales_ledger sl
                    WHERE sll.document_id = sl.document_id
                      AND sl.source_account = NEW.source_account
                      AND sl.entity_type = 'receipt'
                      AND sl.parent_ref_lower = lower(NEW.source_id)
                      AND sll.counts_in_revenue;
                END IF;
            END IF;

            RETURN NULL;
        END $$;

        LOCK TABLE accounting.documents IN SHARE ROW EXCLUSIVE MODE;

        DROP TRIGGER IF EXISTS maintain_sales_ledger ON accounting.documents;
        CREATE TRIGGER maintain_sales_ledger
            AFTER INSERT OR DELETE OR UPDATE OF source_account, source_id, entity_type, kind, status, currency, day, total, number,
                organization_id, organization, native_org_id, native_store_id, store_ids, native_partner_id, partner_ref, partner_title,
                parent_ref, parent_kind, details
            ON accounting.documents
            FOR EACH ROW
            EXECUTE FUNCTION accounting.sync_sales_ledger();

        -- Set-based backfill of accounting.sales_ledger
        WITH classified AS (
            SELECT
                d.id, d.source_account, d.source_id, d.entity_type, d.kind, d.status, d.currency, d.day, d.total, d.number,
                d.organization_id, d.organization, d.native_org_id, d.native_store_id, d.store_ids,
                d.native_partner_id, d.partner_ref, d.partner_title, d.parent_ref, d.details,
                c.doc_kind, c.channel,
                (d.source_account = 'polivalko-native') AS is_native,
                (d.source_account = 'polivalko-native' AND lower(btrim(coalesce(d.details->>'origin', ''))) = 'pos') AS is_native_pos,
                coalesce(nullif(d.details->'raw'->>'currency_iso', ''), d.details->>'currency_iso') AS raw_cur,
                accounting.extract_parent_ref(d.parent_ref, d.details) AS ext_parent_ref,
                lower(nullif(btrim(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id')), '')) AS org_src,
                lower(nullif(btrim(d.partner_ref), '')) AS partner_ref_lower,
                round(abs(d.total), 2) AS abs_total
            FROM accounting.documents d
            CROSS JOIN LATERAL accounting.classify_sales_document(
                d.source_account, d.entity_type, d.kind, d.status, d.day, d.total, d.details
            ) c
            WHERE c.doc_kind IS NOT NULL
        ),
        active_ext_invoices AS (
            SELECT DISTINCT source_account, lower(source_id) AS source_id_lower
            FROM classified
            WHERE NOT is_native AND entity_type = 'invoice' AND doc_kind = 'sale'
        ),
        enriched AS (
            SELECT
                c.*,
                lower(c.ext_parent_ref) AS parent_ref_lower,
                accounting.normalize_currency(c.currency, c.raw_cur) AS norm_currency,
                (lower(btrim(coalesce(c.currency, ''))) IN ('', '0', 'uah', '980')
                 AND lower(btrim(coalesce(c.raw_cur, ''))) IN ('', '0', 'uah', '980')) AS is_uah,
                NOT (NOT c.is_native AND c.entity_type = 'receipt' AND aei.source_id_lower IS NOT NULL) AS counts_in_revenue,
                coalesce(c.native_org_id, org_ref.id) AS resolved_org_id,
                coalesce(c.native_store_id, st_ref.id) AS resolved_store_id,
                coalesce(pt_nat_m.id, c.native_partner_id, pt_ext.id) AS resolved_partner_id,
                coalesce(c.native_partner_id::text, c.partner_ref_lower) AS partner_key,
                CASE
                    WHEN c.is_native_pos THEN accounting.parse_doc_timestamp(c.details->'pos'->>'createdAt', c.day)
                    ELSE accounting.parse_doc_timestamp(c.details->>'date', c.day)
                END AS occurred_at,
                CASE
                    WHEN c.is_native_pos THEN round(coalesce(accounting.stock_number(c.details->'pos'->>'discountAmount'), 0), 2)
                    WHEN NOT c.is_native AND c.entity_type = 'receipt' THEN coalesce(ext_agg.disc_sum, 0)
                    ELSE 0::numeric(18,2)
                END AS disc_amount,
                coalesce(ext_agg.search_txt, '') AS products_search_text
            FROM classified c
            LEFT JOIN active_ext_invoices aei
              ON NOT c.is_native
             AND c.entity_type = 'receipt'
             AND c.ext_parent_ref IS NOT NULL
             AND aei.source_account = c.source_account
             AND aei.source_id_lower = lower(c.ext_parent_ref)
            LEFT JOIN accounting.references org_ref
              ON c.native_org_id IS NULL
             AND c.org_src IS NOT NULL
             AND org_ref.kind = 'organization'
             AND org_ref.source_account = c.source_account
             AND org_ref.source_id IS NOT NULL
             AND lower(org_ref.source_id) = c.org_src
            LEFT JOIN LATERAL (
                SELECT sr.id
                FROM accounting.references sr
                WHERE c.native_store_id IS NULL
                  AND cardinality(coalesce(c.store_ids, ARRAY[]::text[])) > 0
                  AND sr.kind = 'store'
                  AND sr.source_account = c.source_account
                  AND sr.source_id IS NOT NULL
                  AND EXISTS (SELECT 1 FROM unnest(c.store_ids) sid WHERE lower(sid) = lower(sr.source_id))
                ORDER BY sr.title, sr.id
                LIMIT 1
            ) st_ref ON c.native_store_id IS NULL AND cardinality(coalesce(c.store_ids, ARRAY[]::text[])) > 0
            LEFT JOIN accounting.partners pt_nat ON c.native_partner_id IS NOT NULL AND pt_nat.id = c.native_partner_id
            LEFT JOIN accounting.partners pt_nat_m ON pt_nat_m.id = pt_nat.merged_into
            LEFT JOIN LATERAL (
                SELECT coalesce(ep.merged_into, ep.id) AS id
                FROM accounting.partners ep
                WHERE ep.source_account = c.source_account
                  AND ep.source_id IS NOT NULL
                  AND lower(ep.source_id) = c.partner_ref_lower
                LIMIT 1
            ) pt_ext ON c.native_partner_id IS NULL AND c.partner_ref_lower IS NOT NULL
            LEFT JOIN LATERAL (
                SELECT
                    round(coalesce(sum(abs(coalesce(accounting.stock_number(item->>'discount_total'), 0))), 0), 2) AS disc_sum,
                    coalesce(string_agg(
                        CASE WHEN jsonb_typeof(item->'product') = 'object' THEN
                            concat_ws(' ',
                                nullif(btrim(item->'product'->>'title'), ''),
                                nullif(btrim(item->'product'->>'sku'), ''),
                                nullif(btrim(item->'product'->>'code'), '')
                            )
                        END, ' '), '') AS search_txt
                FROM jsonb_array_elements(
                    CASE WHEN jsonb_typeof(c.details->'products') = 'array' THEN c.details->'products' ELSE '[]'::jsonb END
                ) AS item
            ) ext_agg ON jsonb_typeof(c.details->'products') = 'array'
        )
        INSERT INTO accounting.sales_ledger (
            document_id, source_account, source_id, entity_type, doc_kind, channel, number, day, occurred_at,
            currency, is_uah, counts_in_revenue,
            org_id, org_src, organization, store_id, store_ids,
            partner_id, partner_ref_lower, partner_key, partner_title,
            parent_document_id, parent_ref, parent_ref_lower,
            linked_order_id, order_number, shift_id, register_id,
            issue_fiscal_receipt, fiscal_code, fiscal_receipt_json, fiscal_error,
            subtotal, discount_percent, discount_amount, total,
            cash_amount, card_amount, debt_amount, debt_offset_amount,
            gift_certificate_code, gift_certificate_amount, reason, products_search_text
        )
        SELECT
            e.id, e.source_account, e.source_id, e.entity_type, e.doc_kind, e.channel,
            coalesce(nullif(btrim(e.number), ''), e.source_id),
            e.day, e.occurred_at, e.norm_currency, e.is_uah, e.counts_in_revenue,
            e.resolved_org_id, e.org_src, nullif(btrim(e.organization), ''),
            e.resolved_store_id, coalesce(e.store_ids, ARRAY[]::text[]),
            e.resolved_partner_id, e.partner_ref_lower, e.partner_key, nullif(btrim(e.partner_title), ''),
            CASE WHEN e.doc_kind = 'return' AND e.is_native AND accounting.is_uuid_text(e.ext_parent_ref)
                 THEN e.ext_parent_ref::uuid END,
            e.ext_parent_ref, e.parent_ref_lower,
            CASE WHEN e.is_native_pos AND accounting.is_uuid_text(e.details->'pos'->>'orderId')
                 THEN (e.details->'pos'->>'orderId')::uuid END,
            CASE WHEN e.is_native_pos THEN nullif(btrim(e.details->'pos'->>'orderNumber'), '') END,
            CASE WHEN e.is_native_pos AND accounting.is_uuid_text(e.details->'pos'->>'shiftId')
                 THEN (e.details->'pos'->>'shiftId')::uuid END,
            CASE WHEN e.is_native_pos AND accounting.is_uuid_text(e.details->'pos'->>'registerId')
                 THEN (e.details->'pos'->>'registerId')::uuid END,
            CASE WHEN e.is_native_pos THEN coalesce((e.details->'pos'->>'issueFiscalReceipt')::boolean, false) ELSE false END,
            CASE WHEN e.is_native_pos THEN nullif(btrim(e.details->'fiscalReceipt'->>'fiscalCode'), '') END,
            CASE WHEN e.is_native_pos AND jsonb_typeof(e.details->'fiscalReceipt') = 'object' THEN (e.details->'fiscalReceipt')::text END,
            CASE WHEN e.is_native_pos THEN nullif(btrim(e.details->>'fiscalError'), '') END,
            CASE
                WHEN e.is_native_pos THEN round(coalesce(nullif(accounting.stock_number(e.details->'pos'->>'subtotal'), 0), e.abs_total), 2)
                WHEN NOT e.is_native AND e.entity_type = 'receipt' THEN round(e.abs_total + e.disc_amount, 2)
                ELSE e.abs_total
            END AS subtotal,
            CASE
                WHEN e.is_native_pos THEN round(coalesce(accounting.stock_number(e.details->'pos'->>'discountPercent'), 0), 2)
                WHEN NOT e.is_native AND e.entity_type = 'receipt' AND (e.abs_total + e.disc_amount) > 0 AND e.disc_amount > 0
                     THEN round(e.disc_amount / (e.abs_total + e.disc_amount) * 100.0, 2)
                ELSE 0::numeric(7,2)
            END AS discount_percent,
            e.disc_amount,
            e.abs_total,
            CASE
                WHEN e.is_native_pos THEN round(coalesce(accounting.stock_number(e.details->'pos'->>'cashAmount'), 0), 2)
                WHEN NOT e.is_native AND e.entity_type = 'receipt' THEN
                    CASE lower(btrim(coalesce(e.details->>'payment_type', 'cash')))
                        WHEN 'cashless' THEN 0::numeric(18,2)
                        WHEN 'mixed' THEN round(greatest(0::numeric, e.abs_total - least(e.abs_total, greatest(0::numeric, coalesce(accounting.stock_number(e.details->>'cashless'), 0)))), 2)
                        ELSE e.abs_total
                    END
                WHEN NOT e.is_native AND e.entity_type = 'customerReturn' THEN
                    CASE WHEN lower(btrim(coalesce(e.details->>'payment_type', 'cash'))) = 'cashless' THEN 0::numeric(18,2) ELSE e.abs_total END
                ELSE 0::numeric(18,2)
            END AS cash_amount,
            CASE
                WHEN e.is_native_pos THEN round(coalesce(accounting.stock_number(e.details->'pos'->>'cardAmount'), 0), 2)
                WHEN NOT e.is_native AND e.entity_type = 'receipt' THEN
                    CASE lower(btrim(coalesce(e.details->>'payment_type', 'cash')))
                        WHEN 'cashless' THEN e.abs_total
                        WHEN 'mixed' THEN round(least(e.abs_total, greatest(0::numeric, coalesce(accounting.stock_number(e.details->>'cashless'), 0))), 2)
                        ELSE 0::numeric(18,2)
                    END
                WHEN NOT e.is_native AND e.entity_type = 'customerReturn' THEN
                    CASE WHEN lower(btrim(coalesce(e.details->>'payment_type', 'cash'))) = 'cashless' THEN e.abs_total ELSE 0::numeric(18,2) END
                ELSE 0::numeric(18,2)
            END AS card_amount,
            CASE WHEN e.is_native_pos THEN round(coalesce(accounting.stock_number(e.details->'pos'->>'debtAmount'), 0), 2) ELSE 0::numeric(18,2) END,
            CASE WHEN e.is_native_pos THEN round(coalesce(accounting.stock_number(e.details->'pos'->>'debtOffsetAmount'), 0), 2) ELSE 0::numeric(18,2) END,
            CASE WHEN e.is_native_pos THEN nullif(btrim(e.details->'pos'->>'giftCertificateCode'), '') END,
            CASE WHEN e.is_native_pos THEN round(coalesce(accounting.stock_number(e.details->'pos'->>'giftCertificateAmount'), 0), 2) ELSE 0::numeric(18,2) END,
            CASE
                WHEN e.is_native_pos THEN nullif(btrim(e.details->'pos'->>'reason'), '')
                WHEN NOT e.is_native THEN coalesce(nullif(btrim(e.details->>'note'), ''), nullif(btrim(e.details->>'comment'), ''))
            END,
            e.products_search_text
        FROM enriched e
        ON CONFLICT (document_id) DO NOTHING;

        -- Link external returns to parent sales in backfill
        UPDATE accounting.sales_ledger ret
        SET parent_document_id = parent.document_id
        FROM (
            SELECT DISTINCT ON (source_account, lower(source_id))
                source_account, lower(source_id) AS source_id_lower, document_id
            FROM accounting.sales_ledger
            WHERE doc_kind = 'sale'
            ORDER BY source_account, lower(source_id), (entity_type = 'receipt') DESC, document_id
        ) parent
        WHERE ret.doc_kind = 'return'
          AND ret.parent_document_id IS NULL
          AND ret.parent_ref_lower IS NOT NULL
          AND parent.source_account = ret.source_account
          AND parent.source_id_lower = ret.parent_ref_lower;

        -- Backfill accounting.sales_ledger_lines
        WITH raw_lines AS (
            SELECT
                sl.document_id,
                (sl.source_account = 'polivalko-native') AS is_native,
                sl.day, sl.doc_kind, sl.channel, sl.counts_in_revenue, sl.is_uah, sl.linked_order_id,
                t.pos::int AS position,
                nullif(btrim(t.item->'product'->>'id'), '') AS raw_prod_id,
                nullif(btrim(t.item->'product'->>'code'), '') AS prod_code,
                coalesce(
                    nullif(btrim(t.item->'product'->>'sku'), ''),
                    nullif(btrim(t.item->'product'->>'code'), ''),
                    ''
                ) AS prod_sku,
                coalesce(nullif(btrim(t.item->'product'->>'title'), ''), 'Товар') AS prod_name,
                abs(coalesce(accounting.stock_number(t.item->>'quantity'), 0)) AS qty,
                abs(coalesce(accounting.stock_number(t.item->>'price'), 0)) AS raw_price,
                abs(coalesce(accounting.stock_number(t.item->>'listPrice'), 0)) AS raw_list_price,
                round(abs(coalesce(accounting.stock_number(t.item->>'discount_total'), 0)), 2) AS disc_total,
                coalesce(accounting.stock_number(t.item->>'total'), 0) AS raw_total,
                CASE trim(trailing '.' from lower(btrim(coalesce(
                    t.item->'product'->'unit'->>'title',
                    CASE WHEN jsonb_typeof(t.item->'product'->'unit') IN ('string', 'number') THEN t.item->'product'->>'unit' END,
                    ''
                ))))
                    WHEN '2009' THEN 'шт'
                    WHEN '0301' THEN 'кг'
                    WHEN '301' THEN 'кг'
                    WHEN '0138' THEN 'л'
                    WHEN '138' THEN 'л'
                    ELSE nullif(trim(trailing '.' from lower(btrim(coalesce(
                        t.item->'product'->'unit'->>'title',
                        CASE WHEN jsonb_typeof(t.item->'product'->'unit') IN ('string', 'number') THEN t.item->'product'->>'unit' END,
                        ''
                    )))), '')
                END AS unit_key
            FROM accounting.sales_ledger sl
            JOIN accounting.documents d ON d.id = sl.document_id
            CROSS JOIN LATERAL jsonb_array_elements(
                CASE WHEN jsonb_typeof(d.details->'products') = 'array' THEN d.details->'products' ELSE '[]'::jsonb END
            ) WITH ORDINALITY AS t(item, pos)
            WHERE jsonb_typeof(t.item) = 'object'
              AND jsonb_typeof(t.item->'product') = 'object'
        ),
        calc AS (
            SELECT
                r.*,
                CASE WHEN r.raw_total <> 0 THEN round(abs(r.raw_total), 2) ELSE round(r.qty * r.raw_price, 2) END AS line_total
            FROM raw_lines r
            WHERE NOT r.is_native OR accounting.is_uuid_text(r.raw_prod_id)
        ),
        priced AS (
            SELECT
                c.*,
                CASE
                    WHEN c.raw_price > 0 THEN round(c.raw_price, 2)
                    WHEN c.qty > 0 THEN round(c.line_total / c.qty, 2)
                    ELSE 0::numeric(18,2)
                END AS eff_price,
                CASE
                    WHEN c.raw_list_price > 0 THEN round(c.raw_list_price, 2)
                    WHEN c.disc_total > 0 AND c.qty > 0 THEN round((c.line_total + c.disc_total) / c.qty, 2)
                    WHEN c.raw_price > 0 THEN round(c.raw_price, 2)
                    WHEN c.qty > 0 THEN round(c.line_total / c.qty, 2)
                    ELSE 0::numeric(18,2)
                END AS list_price
            FROM calc c
        )
        INSERT INTO accounting.sales_ledger_lines (
            document_id, position, day, doc_kind, channel, counts_in_revenue, is_uah, linked_order_id,
            product_id, fallback_product_id, product_code, product_sku, product_name,
            quantity, price, list_price, discount_total, line_total, unit_key, is_native_unit
        )
        SELECT
            p.document_id, p.position, p.day, p.doc_kind, p.channel, p.counts_in_revenue, p.is_uah, p.linked_order_id,
            coalesce(
                CASE WHEN p.is_native AND accounting.is_uuid_text(p.raw_prod_id) THEN p.raw_prod_id::uuid END,
                cp_code.id,
                cp_ref.id
            ) AS product_id,
            coalesce(
                CASE WHEN accounting.is_uuid_text(p.raw_prod_id) THEN p.raw_prod_id::uuid END,
                md5(
                    CASE
                        WHEN p.prod_code IS NOT NULL THEN 'dntrade:code:' || lower(p.prod_code)
                        WHEN p.prod_sku <> '' THEN 'dntrade:sku:' || lower(p.prod_sku)
                        ELSE 'dntrade:line:' || p.document_id::text || ':' || (p.position - 1)::text || ':' || p.prod_name
                    END
                )::uuid
            ) AS fallback_product_id,
            p.prod_code, p.prod_sku, p.prod_name,
            round(p.qty, 3),
            p.eff_price,
            CASE WHEN p.list_price > 0 THEN p.list_price ELSE p.eff_price END,
            p.disc_total,
            p.line_total,
            CASE WHEN p.is_native THEN 'catalog-base' ELSE p.unit_key END,
            p.is_native
        FROM priced p
        LEFT JOIN catalog.products cp_code
          ON NOT p.is_native
         AND p.prod_code IS NOT NULL
         AND cp_code.navkolo_id = 'dntrade-code:' || p.prod_code
        LEFT JOIN catalog.products cp_ref
          ON NOT p.is_native
         AND cp_code.id IS NULL
         AND p.raw_prod_id IS NOT NULL
         AND lower(cp_ref.navkolo_id) = lower(p.raw_prod_id)
        ON CONFLICT (document_id, position) DO NOTHING;

        -- Canonical POS & Sales Views (indexed org_id/store_id/product_id maintained by triggers; live partner merge resolution)
        CREATE OR REPLACE VIEW accounting.pos_sales_view AS
        SELECT
            sl.document_id,
            sl.source_account,
            sl.source_id,
            sl.doc_kind,
            sl.channel,
            sl.number,
            sl.day,
            sl.occurred_at,
            sl.currency,
            sl.is_uah,
            sl.counts_in_revenue,
            sl.subtotal,
            sl.discount_percent,
            sl.discount_amount,
            sl.total,
            sl.cash_amount,
            sl.card_amount,
            sl.debt_amount,
            sl.debt_offset_amount,
            sl.gift_certificate_code,
            sl.gift_certificate_amount,
            sl.org_id,
            coalesce(org_direct.title, sl.organization, '') AS organization,
            sl.store_id,
            coalesce(st_direct.title, '') AS store_title,
            coalesce(pt_merged.id, pt_direct.id) AS partner_id,
            coalesce(pt_merged.title, pt_direct.title, sl.partner_title, 'Кінцевий споживач') AS partner_title,
            coalesce(pt_merged.phone, pt_direct.phone) AS partner_phone,
            coalesce(pt_merged.phone_digits, pt_direct.phone_digits) AS partner_phone_digits,
            sl.shift_id,
            sl.register_id,
            sl.issue_fiscal_receipt,
            sl.order_number,
            sl.linked_order_id,
            sl.reason,
            sl.parent_document_id,
            sl.parent_ref,
            sl.fiscal_code,
            sl.fiscal_receipt_json,
            sl.fiscal_error,
            sl.products_search_text
        FROM accounting.sales_ledger sl
        LEFT JOIN accounting.references org_direct ON org_direct.id = sl.org_id
        LEFT JOIN accounting.references st_direct ON st_direct.id = sl.store_id
        LEFT JOIN accounting.partners pt_direct ON pt_direct.id = sl.partner_id
        LEFT JOIN accounting.partners pt_merged ON pt_merged.id = pt_direct.merged_into;

        CREATE OR REPLACE VIEW accounting.sales_lines_view AS
        SELECT
            l.document_id,
            l.position,
            l.day,
            l.doc_kind,
            l.channel,
            l.counts_in_revenue,
            l.is_uah,
            l.linked_order_id,
            l.product_id AS catalog_product_id,
            coalesce(l.product_id, l.fallback_product_id) AS effective_product_id,
            l.product_code,
            l.product_sku,
            l.product_name,
            l.quantity,
            l.price,
            l.list_price,
            l.discount_total,
            l.line_total,
            l.unit_key,
            l.is_native_unit
        FROM accounting.sales_ledger_lines l;

        -- =====================================================================
        -- 2. Extend dntrade_money_entries + Unified Money, Expense & POS Cash Views
        -- =====================================================================
        ALTER TABLE accounting.dntrade_money_entries
            ADD COLUMN IF NOT EXISTS org_id uuid NULL,
            ADD COLUMN IF NOT EXISTS store_id uuid NULL,
            ADD COLUMN IF NOT EXISTS store_ids text[] NOT NULL DEFAULT ARRAY[]::text[],
            ADD COLUMN IF NOT EXISTS is_uah boolean NOT NULL DEFAULT true,
            ADD COLUMN IF NOT EXISTS is_cash_order boolean NOT NULL DEFAULT false,
            ADD COLUMN IF NOT EXISTS cash_order_kind text NULL,
            ADD COLUMN IF NOT EXISTS cash_order_reason text NULL;

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_pos_cash
            ON accounting.dntrade_money_entries (org_id, day DESC, created_at DESC)
            WHERE is_cash_order AND in_money_accounts AND is_uah;

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_unresolved_org
            ON accounting.dntrade_money_entries (org_src)
            WHERE org_id IS NULL AND org_src IS NOT NULL;

        CREATE OR REPLACE FUNCTION accounting.sync_dntrade_document_projections()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_org_src text;
            v_org_id uuid;
            v_store_id uuid;
            v_store_ids text[];
            v_status_norm text;
            v_raw_status text;
            v_status_settlement text;
            v_kind_lower text;
            v_pay_type text;
            v_currency text;
            v_is_uah boolean;
            v_num_display text;
            v_num_tax text;
            v_note text;
            v_created_by text;
            v_created_at timestamptz;
            v_cost_title text;
            v_exp_cat text;
            v_exp_ref text;
            v_in_money boolean;
            v_in_expense boolean;
            v_is_cash_order boolean;
            v_co_kind text;
            v_co_prefix text;
            v_co_detail text;
            v_co_reason text;
            v_cashless numeric(22,2);
            v_cash_amt numeric(22,2);
            v_bank_amt numeric(22,2);
            v_tax_rule text;
            v_tax_kind text;
            v_tax_ref text;
            v_partner_title_clean text;
            v_partner_ref_lower text;
            v_debit numeric(22,2);
            v_credit numeric(22,2);
            v_queue_kind text;
        BEGIN
            IF TG_OP = 'INSERT' AND NEW.source_account <> 'valko-dntrade' THEN
                RETURN NULL;
            END IF;
            IF TG_OP = 'UPDATE' AND OLD.source_account <> 'valko-dntrade' AND NEW.source_account <> 'valko-dntrade' THEN
                RETURN NULL;
            END IF;

            IF TG_OP = 'UPDATE' AND OLD.source_account = 'valko-dntrade' THEN
                DELETE FROM accounting.dntrade_money_entries WHERE document_id = OLD.id;
                DELETE FROM accounting.dntrade_settlement_docs WHERE document_id = OLD.id;
            END IF;

            IF NEW.source_account <> 'valko-dntrade'
               OR NEW.day IS NULL
               OR NEW.total IS NULL
               OR NEW.total = 0 THEN
                RETURN NULL;
            END IF;

            v_org_src := lower(nullif(btrim(coalesce(nullif(NEW.organization_id, ''), NEW.details->'organization'->>'external_id')), ''));
            IF v_org_src IS NOT NULL THEN
                SELECT r.id INTO v_org_id
                FROM accounting.references r
                WHERE r.kind = 'organization'
                  AND r.source_account = 'valko-dntrade'
                  AND r.source_id IS NOT NULL
                  AND lower(r.source_id) = v_org_src
                LIMIT 1;
            END IF;

            v_store_ids := coalesce(NEW.store_ids, ARRAY[]::text[]);
            IF cardinality(v_store_ids) > 0 THEN
                SELECT sr.id INTO v_store_id
                FROM accounting.references sr
                WHERE sr.kind = 'store'
                  AND sr.source_account = 'valko-dntrade'
                  AND sr.source_id IS NOT NULL
                  AND EXISTS (SELECT 1 FROM unnest(v_store_ids) sid WHERE lower(sid) = lower(sr.source_id))
                ORDER BY sr.title, sr.id
                LIMIT 1;
            END IF;

            v_kind_lower := lower(coalesce(NEW.kind, ''));
            v_status_norm := lower(btrim(coalesce(NEW.status, '')));
            v_raw_status := lower(btrim(coalesce(NEW.details->>'status', '')));

            -- 1. Project accounting.dntrade_money_entries (MoneyAccounts + ExpenseConstructor + TaxIncomeRegister + POS Cash)
            IF v_status_norm IN ('active', 'posted', 'активний', 'активна')
               AND v_raw_status NOT IN ('inactive', 'deactivated', 'deleted', 'draft', 'cancelled', 'canceled',
                                        'видалений', 'видалена', 'деактивований', 'деактивована', 'чернетка')
               AND NEW.entity_type IN ('receipt', 'customerReturn', 'cashOrder', 'bankPayment') THEN

                v_pay_type := lower(coalesce(NEW.details->>'payment_type', ''));
                v_currency := accounting.normalize_currency(NEW.currency, NEW.details->>'currency_iso');
                v_is_uah := lower(btrim(coalesce(nullif(NEW.currency, ''), NEW.details->>'currency_iso', 'uah'))) IN ('', '0', 'uah', '980');
                v_num_display := coalesce(nullif(btrim(NEW.number), ''), NEW.source_id);
                v_num_tax := v_num_display;
                v_partner_title_clean := nullif(btrim(coalesce(NEW.partner_title, '')), '');
                v_note := nullif(btrim(concat_ws(' · ',
                    CASE WHEN lower(coalesce(v_partner_title_clean, '')) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець')
                         THEN NULL
                         ELSE v_partner_title_clean
                    END,
                    nullif(btrim(NEW.details->>'note'), '')
                )), '');
                v_created_by := CASE WHEN nullif(btrim(NEW.details->'user'->>'name'), '') IS NOT NULL
                                     THEN btrim(NEW.details->'user'->>'name') || ' · DNTrade'
                                     ELSE 'DNTrade'
                                END;
                v_created_at := accounting.parse_doc_timestamp(NEW.details->>'date', NEW.day);

                IF NEW.entity_type = 'receipt' AND v_status_norm = 'active' THEN
                    IF v_pay_type = 'mixed' THEN
                        v_cashless := round(coalesce(accounting.stock_number(NEW.details->>'cashless'), 0), 2);
                        v_cash_amt := round(NEW.total - v_cashless, 2);
                        v_bank_amt := v_cashless;
                        IF v_cash_amt <> 0 THEN
                            INSERT INTO accounting.dntrade_money_entries (
                                entry_id, document_id, org_id, org_src, store_id, store_ids, organization, account_kind, day, tx_kind, amount,
                                category, reference, note, created_by, created_at, currency, is_uah,
                                in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                            ) VALUES (
                                NEW.id, NEW.id, v_org_id, v_org_src, v_store_id, v_store_ids, NEW.organization, 'cash', NEW.day, 'order_payment', v_cash_amt,
                                'Продаж готівкою (DNTrade)', 'Чек №' || v_num_display, v_note, v_created_by, v_created_at, v_currency, v_is_uah,
                                (NEW.status = 'active'), false,
                                CASE WHEN NEW.total > 0 AND round(abs(NEW.total) - coalesce(accounting.stock_number(NEW.details->>'cashless'), 0), 2) <> 0 THEN 'receipt' END,
                                'order_payment',
                                CASE WHEN NEW.total > 0 THEN round(abs(NEW.total) - coalesce(accounting.stock_number(NEW.details->>'cashless'), 0), 2)::numeric(22,2) END,
                                'Чек №' || v_num_tax || ' (DNTrade)'
                            );
                        END IF;
                        IF v_bank_amt <> 0 THEN
                            INSERT INTO accounting.dntrade_money_entries (
                                entry_id, document_id, org_id, org_src, store_id, store_ids, organization, account_kind, day, tx_kind, amount,
                                category, reference, note, created_by, created_at, currency, is_uah,
                                in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                            ) VALUES (
                                md5(NEW.id::text || ':bank')::uuid, NEW.id, v_org_id, v_org_src, v_store_id, v_store_ids, NEW.organization, 'bank', NEW.day, 'order_payment', v_bank_amt,
                                'Продаж карткою (DNTrade)', 'Чек №' || v_num_display, v_note, v_created_by, v_created_at, v_currency, v_is_uah,
                                (NEW.status = 'active'), false,
                                CASE WHEN NEW.total > 0 THEN 'receipt' END,
                                'order_payment',
                                CASE WHEN NEW.total > 0 THEN v_bank_amt END,
                                'Чек №' || v_num_tax || ' (DNTrade)'
                            );
                        END IF;
                    ELSE
                        INSERT INTO accounting.dntrade_money_entries (
                            entry_id, document_id, org_id, org_src, store_id, store_ids, organization, account_kind, day, tx_kind, amount,
                            category, reference, note, created_by, created_at, currency, is_uah,
                            in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                        ) VALUES (
                            NEW.id, NEW.id, v_org_id, v_org_src, v_store_id, v_store_ids, NEW.organization,
                            CASE WHEN v_pay_type = 'cashless' THEN 'bank' ELSE 'cash' END,
                            NEW.day, 'order_payment', round(NEW.total, 2),
                            CASE WHEN v_pay_type = 'cashless' THEN 'Продаж карткою (DNTrade)' ELSE 'Продаж готівкою (DNTrade)' END,
                            'Чек №' || v_num_display, v_note, v_created_by, v_created_at, v_currency, v_is_uah,
                            (NEW.status = 'active'), false,
                            CASE WHEN NEW.total > 0 THEN 'receipt' END,
                            'order_payment',
                            CASE WHEN NEW.total > 0 THEN round(abs(NEW.total), 2)::numeric(22,2) END,
                            'Чек №' || v_num_tax || ' (DNTrade)'
                        );
                    END IF;

                ELSIF NEW.entity_type = 'customerReturn' AND v_status_norm = 'active' THEN
                    INSERT INTO accounting.dntrade_money_entries (
                        entry_id, document_id, org_id, org_src, store_id, store_ids, organization, account_kind, day, tx_kind, amount,
                        category, reference, note, created_by, created_at, currency, is_uah,
                        in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                    ) VALUES (
                        NEW.id, NEW.id, v_org_id, v_org_src, v_store_id, v_store_ids, NEW.organization,
                        CASE WHEN v_pay_type = 'cashless' THEN 'bank' ELSE 'cash' END,
                        NEW.day, 'order_refund', round(-NEW.total, 2),
                        'Повернення покупцю (DNTrade)', 'Повернення №' || v_num_display, v_note, v_created_by, v_created_at, v_currency, v_is_uah,
                        (NEW.status = 'active'), false,
                        CASE WHEN NEW.total > 0 THEN 'refund' END,
                        'order_refund',
                        CASE WHEN NEW.total > 0 THEN round(-abs(NEW.total), 2)::numeric(22,2) END,
                        'Повернення №' || v_num_tax || ' (DNTrade)'
                    );

                ELSIF NEW.entity_type = 'cashOrder' THEN
                    v_cost_title := nullif(btrim(NEW.details->'cost'->>'title'), '');
                    v_is_cash_order := v_kind_lower IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance');
                    v_in_money := v_is_cash_order;
                    v_in_expense := (NEW.status = 'active') AND NEW.total > 0 AND v_kind_lower IN ('other_cost', 'costs_out');
                    v_tax_rule := CASE
                        WHEN v_status_norm = 'active' AND NEW.total > 0 AND v_kind_lower = 'in' AND (
                            nullif(btrim(coalesce(NEW.parent_ref, '')), '') IS NOT NULL
                            OR (
                                nullif(btrim(coalesce(NEW.partner_ref, '')), '') IS NOT NULL
                                AND lower(btrim(coalesce(NEW.partner_title, ''))) NOT IN ('', 'клієнти', 'кінцевий споживач', 'основний роздрібний покупець', 'основеий роздрібний покупець')
                            )
                        ) THEN 'review'
                    END;
                    IF v_in_money OR v_in_expense OR v_tax_rule IS NOT NULL OR v_is_cash_order THEN
                        v_exp_cat := CASE WHEN v_in_expense THEN accounting.map_dntrade_expense_category(NEW.entity_type, NEW.kind, v_cost_title) END;
                        v_exp_ref := CASE WHEN v_in_expense THEN
                            CASE WHEN v_cost_title IS NOT NULL THEN v_cost_title || ' · №' || v_num_display
                                 ELSE 'Витрата DNTrade №' || v_num_display
                            END
                        END;
                        IF v_is_cash_order THEN
                            v_co_kind := CASE WHEN v_kind_lower IN ('in', 'in_start') THEN 'cash_in' ELSE 'cash_out' END;
                            v_co_prefix := CASE WHEN v_co_kind = 'cash_in' THEN 'ПКО №' || v_num_display ELSE 'ВКО №' || v_num_display END;
                            v_co_detail := nullif(btrim(concat_ws(' · ', v_cost_title, nullif(btrim(NEW.details->>'note'), ''))), '');
                            v_co_reason := left(CASE WHEN v_co_detail IS NOT NULL THEN v_co_prefix || ' · ' || v_co_detail ELSE v_co_prefix || ' (DNTrade)' END, 300);
                        END IF;
                        INSERT INTO accounting.dntrade_money_entries (
                            entry_id, document_id, org_id, org_src, store_id, store_ids, organization, account_kind, day, tx_kind, amount,
                            category, reference, note, created_by, created_at, currency, is_uah,
                            in_money_accounts, in_expenses, expense_amount, expense_reference, expense_category, expense_category_lower,
                            tax_base_rule, tax_tx_kind, tax_amount, tax_reference,
                            is_cash_order, cash_order_kind, cash_order_reason
                        ) VALUES (
                            NEW.id, NEW.id, v_org_id, v_org_src, v_store_id, v_store_ids, NEW.organization, 'cash', NEW.day,
                            CASE WHEN v_kind_lower IN ('in', 'in_start') THEN 'income' ELSE 'expense' END,
                            CASE WHEN v_kind_lower IN ('in', 'in_start') THEN round(NEW.total, 2) ELSE round(-NEW.total, 2) END,
                            CASE
                                WHEN v_kind_lower IN ('in', 'in_start') THEN 'Внесення в касу (DNTrade)'
                                WHEN v_kind_lower = 'correct' THEN 'Інкасація / вилучення (DNTrade)'
                                ELSE coalesce(v_cost_title, 'Видача з каси (DNTrade)')
                            END,
                            CASE
                                WHEN v_kind_lower IN ('in', 'in_start') THEN 'ПКО №' || v_num_display
                                WHEN v_kind_lower = 'correct' THEN 'Вилучення №' || v_num_display
                                ELSE 'ВКО №' || v_num_display
                            END,
                            v_note, v_created_by, v_created_at, v_currency, v_is_uah,
                            v_in_money, v_in_expense,
                            CASE WHEN v_in_expense THEN round(abs(NEW.total), 2) END,
                            v_exp_ref, v_exp_cat, lower(v_exp_cat),
                            v_tax_rule,
                            CASE WHEN v_tax_rule IS NOT NULL THEN 'invoice_payment' END,
                            CASE WHEN v_tax_rule IS NOT NULL THEN round(abs(NEW.total), 2)::numeric(22,2) END,
                            CASE WHEN v_tax_rule IS NOT NULL THEN
                                'ПКО №' || v_num_tax
                                || CASE WHEN v_partner_title_clean IS NOT NULL THEN ' · ' || v_partner_title_clean ELSE '' END
                                || ' (DNTrade)'
                            END,
                            v_is_cash_order, v_co_kind, v_co_reason
                        );
                    END IF;

                ELSIF NEW.entity_type = 'bankPayment' AND v_status_norm = 'active' THEN
                    v_cost_title := nullif(btrim(NEW.details->'cost'->>'title'), '');
                    v_in_money := (NEW.status = 'active') AND v_kind_lower IN ('in', 'out', 'salary', 'costs_out');
                    v_in_expense := (NEW.status = 'active') AND NEW.total > 0 AND (
                        v_kind_lower IN ('salary', 'costs_out', 'other_cost')
                        OR (v_kind_lower = 'out' AND v_cost_title IS NOT NULL)
                    );
                    IF NEW.total > 0 AND v_kind_lower = 'in' THEN
                        v_tax_rule := CASE
                            WHEN nullif(btrim(coalesce(NEW.partner_ref, NEW.partner_title, '')), '') IS NOT NULL
                              OR nullif(btrim(coalesce(NEW.parent_ref, '')), '') IS NOT NULL
                            THEN 'receipt'
                            ELSE 'review'
                        END;
                        v_tax_kind := CASE
                            WHEN nullif(btrim(coalesce(NEW.partner_ref, NEW.partner_title, '')), '') IS NOT NULL
                            THEN 'invoice_payment'
                            ELSE 'income'
                        END;
                        v_tax_ref := 'Банк №' || v_num_tax
                            || CASE WHEN v_partner_title_clean IS NOT NULL THEN ' · ' || v_partner_title_clean ELSE '' END
                            || ' (DNTrade)';
                    END IF;
                    IF v_in_money OR v_in_expense OR v_tax_rule IS NOT NULL THEN
                        v_exp_cat := CASE WHEN v_in_expense THEN accounting.map_dntrade_expense_category(NEW.entity_type, NEW.kind, v_cost_title) END;
                        v_exp_ref := CASE WHEN v_in_expense THEN
                            CASE
                                WHEN v_kind_lower = 'salary' THEN 'Зарплата (банк №' || v_num_display || ')'
                                WHEN v_cost_title IS NOT NULL THEN v_cost_title || ' · №' || v_num_display
                                ELSE 'Витрата DNTrade №' || v_num_display
                            END
                        END;
                        INSERT INTO accounting.dntrade_money_entries (
                            entry_id, document_id, org_id, org_src, store_id, store_ids, organization, account_kind, day, tx_kind, amount,
                            category, reference, note, created_by, created_at, currency, is_uah,
                            in_money_accounts, in_expenses, expense_amount, expense_reference, expense_category, expense_category_lower,
                            tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                        ) VALUES (
                            NEW.id, NEW.id, v_org_id, v_org_src, v_store_id, v_store_ids, NEW.organization, 'bank', NEW.day,
                            CASE WHEN v_kind_lower = 'in' THEN 'income' ELSE 'expense' END,
                            CASE WHEN v_kind_lower = 'in' THEN round(NEW.total, 2) ELSE round(-NEW.total, 2) END,
                            CASE
                                WHEN v_kind_lower = 'in' THEN 'Надходження на рахунок (DNTrade)'
                                WHEN v_kind_lower = 'salary' THEN 'Зарплата (DNTrade)'
                                ELSE 'Списання з рахунку (DNTrade)'
                            END,
                            'Банк №' || v_num_display, v_note, v_created_by, v_created_at, v_currency, v_is_uah,
                            v_in_money, v_in_expense,
                            CASE WHEN v_in_expense THEN round(abs(NEW.total), 2) END,
                            v_exp_ref, v_exp_cat, lower(v_exp_cat),
                            v_tax_rule, v_tax_kind,
                            CASE WHEN v_tax_rule IS NOT NULL THEN round(abs(NEW.total), 2)::numeric(22,2) END,
                            v_tax_ref
                        );
                    END IF;
                END IF;
            END IF;

            -- 2. Project accounting.dntrade_settlement_docs (Partner Balances & Payment Queue)
            v_status_settlement := lower(btrim(coalesce(nullif(btrim(NEW.status), ''), NEW.details->>'status', '')));
            v_partner_ref_lower := lower(nullif(btrim(NEW.partner_ref), ''));
            IF v_org_src IS NOT NULL
               AND (NEW.native_partner_id IS NOT NULL OR v_partner_ref_lower IS NOT NULL)
               AND v_status_settlement IN ('active', 'posted', 'активний', 'активна')
               AND (
                   (NEW.entity_type = 'invoice' AND v_kind_lower IN ('in', 'comming', 'out', 'back_from_provider'))
                   OR NEW.entity_type IN ('supplierReturn', 'customerReturn')
                   OR (NEW.entity_type IN ('bankPayment', 'cashOrder') AND v_kind_lower IN ('in', 'out'))
               ) THEN

                v_is_uah := lower(btrim(coalesce(NEW.currency, ''))) IN ('', '980', 'uah');
                v_currency := accounting.normalize_currency(NEW.currency, NULL);

                v_debit := CASE
                    WHEN (NEW.entity_type = 'invoice' AND v_kind_lower IN ('out', 'back_from_provider'))
                         OR NEW.entity_type = 'supplierReturn'
                         OR (NEW.entity_type IN ('bankPayment', 'cashOrder') AND v_kind_lower = 'out')
                    THEN round(abs(NEW.total), 2)
                    ELSE 0
                END;

                v_credit := CASE
                    WHEN (NEW.entity_type = 'invoice' AND v_kind_lower IN ('in', 'comming'))
                         OR NEW.entity_type = 'customerReturn'
                         OR (NEW.entity_type IN ('bankPayment', 'cashOrder') AND v_kind_lower = 'in')
                    THEN round(abs(NEW.total), 2)
                    ELSE 0
                END;

                v_queue_kind := CASE
                    WHEN NEW.total > 0 AND ((NEW.entity_type = 'invoice' AND v_kind_lower IN ('out', 'back_from_provider')) OR NEW.entity_type = 'supplierReturn')
                        THEN 'receivable'
                    WHEN NEW.total > 0 AND ((NEW.entity_type = 'invoice' AND v_kind_lower IN ('in', 'comming')) OR NEW.entity_type = 'customerReturn')
                        THEN 'payable'
                    ELSE NULL
                END;

                INSERT INTO accounting.dntrade_settlement_docs (
                    document_id, org_src, native_partner_id, partner_ref_lower, currency, is_uah, day, debit, credit, queue_kind, due
                ) VALUES (
                    NEW.id, v_org_src, NEW.native_partner_id, v_partner_ref_lower, v_currency, v_is_uah, NEW.day, v_debit, v_credit, v_queue_kind, round(abs(NEW.total), 2)
                );
            END IF;

            RETURN NULL;
        END $$;

        -- Backfill new columns on existing accounting.dntrade_money_entries
        UPDATE accounting.dntrade_money_entries e
        SET
            org_id = org_ref.id,
            store_id = st_ref.id,
            store_ids = coalesce(d.store_ids, ARRAY[]::text[]),
            is_uah = lower(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso', 'uah'))) IN ('', '0', 'uah', '980'),
            is_cash_order = (d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance')),
            cash_order_kind = CASE
                WHEN d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('in', 'in_start') THEN 'cash_in'
                WHEN d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('correct', 'out', 'costs_out', 'advance') THEN 'cash_out'
            END,
            cash_order_reason = CASE
                WHEN d.entity_type = 'cashOrder' AND lower(coalesce(d.kind, '')) IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance') THEN
                    left(
                        (CASE WHEN lower(coalesce(d.kind, '')) IN ('in', 'in_start') THEN 'ПКО №' ELSE 'ВКО №' END)
                        || coalesce(nullif(btrim(d.number), ''), d.source_id)
                        || CASE
                            WHEN nullif(btrim(concat_ws(' · ', nullif(btrim(d.details->'cost'->>'title'), ''), nullif(btrim(d.details->>'note'), ''))), '') IS NOT NULL
                            THEN ' · ' || btrim(concat_ws(' · ', nullif(btrim(d.details->'cost'->>'title'), ''), nullif(btrim(d.details->>'note'), '')))
                            ELSE ' (DNTrade)'
                        END,
                        300
                    )
            END
        FROM accounting.documents d
        LEFT JOIN accounting.references org_ref
          ON org_ref.kind = 'organization'
         AND org_ref.source_account = 'valko-dntrade'
         AND org_ref.source_id IS NOT NULL
         AND lower(org_ref.source_id) = lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id'))
        LEFT JOIN LATERAL (
            SELECT sr.id
            FROM accounting.references sr
            WHERE cardinality(coalesce(d.store_ids, ARRAY[]::text[])) > 0
              AND sr.kind = 'store'
              AND sr.source_account = 'valko-dntrade'
              AND sr.source_id IS NOT NULL
              AND EXISTS (SELECT 1 FROM unnest(d.store_ids) sid WHERE lower(sid) = lower(sr.source_id))
            ORDER BY sr.title, sr.id
            LIMIT 1
        ) st_ref ON cardinality(coalesce(d.store_ids, ARRAY[]::text[])) > 0
        WHERE e.document_id = d.id;

        -- Unified POS Cash Operations View (native pos_cash_operations + imported cash orders)
        CREATE OR REPLACE VIEW accounting.pos_cash_ledger AS
        SELECT
            c.id,
            c.shift_id,
            c.register_id,
            c.org_id,
            o.title AS organization,
            c.store_id,
            s.title AS store,
            c.cash_account_id,
            ca.title AS cash_account_title,
            c.counterparty_account_id,
            cp.title AS counterparty_account_title,
            c.kind,
            c.amount,
            c.reason,
            c.day,
            c.created_at,
            c.created_by,
            c.fiscal_receipt_id,
            c.fiscal_code,
            c.fiscal_url,
            c.fiscal_error,
            'polivalko-native'::text AS source_account
        FROM accounting.pos_cash_operations c
        JOIN accounting.references o ON o.id = c.org_id
        JOIN accounting.references s ON s.id = c.store_id
        JOIN accounting.money_accounts ca ON ca.id = c.cash_account_id
        LEFT JOIN accounting.money_accounts cp ON cp.id = c.counterparty_account_id
        UNION ALL
        SELECT
            e.document_id AS id,
            NULL::uuid AS shift_id,
            NULL::uuid AS register_id,
            e.org_id,
            coalesce(org_direct.title, nullif(btrim(e.organization), ''), '') AS organization,
            e.store_id,
            coalesce(st_direct.title, '') AS store,
            '00000000-0000-0000-0000-000000000000'::uuid AS cash_account_id,
            'Каса (DNTrade)'::text AS cash_account_title,
            NULL::uuid AS counterparty_account_id,
            NULL::text AS counterparty_account_title,
            e.cash_order_kind AS kind,
            round(abs(e.amount), 2)::numeric(14,2) AS amount,
            e.cash_order_reason AS reason,
            e.day,
            e.created_at,
            e.created_by,
            NULL::text AS fiscal_receipt_id,
            NULL::text AS fiscal_code,
            NULL::text AS fiscal_url,
            NULL::text AS fiscal_error,
            'valko-dntrade'::text AS source_account
        FROM accounting.dntrade_money_entries e
        LEFT JOIN accounting.references org_direct ON org_direct.id = e.org_id
        LEFT JOIN accounting.references st_direct ON st_direct.id = e.store_id
        WHERE e.is_cash_order
          AND e.in_money_accounts
          AND e.is_uah;

        -- Unified Money Ledger View (native money_value_dates + imported cash/bank movements)
        CREATE OR REPLACE VIEW accounting.money_ledger AS
        WITH acct_map AS (
            SELECT DISTINCT ON (ma.org_id, ma.kind)
                   ma.id, ma.title, ma.kind, ma.org_id, ma.iban,
                   lower(o.source_id) AS org_src, o.title AS organization
            FROM accounting.money_accounts ma
            JOIN accounting.references o
              ON o.id = ma.org_id
             AND o.kind = 'organization'
             AND o.source_account = 'valko-dntrade'
             AND o.source_id IS NOT NULL
            WHERE NOT ma.is_archived
            ORDER BY ma.org_id, ma.kind, ma.id
        )
        SELECT
            t.id,
            t.account_id,
            a.title AS account_title,
            a.kind AS account_kind,
            a.iban AS account_iban,
            a.org_id,
            o.title AS organization,
            t.day,
            t.value_day,
            t.kind,
            t.amount,
            t.category,
            t.reference,
            t.note,
            t.transfer_pair_id,
            t.invoice_payment_id,
            t.order_id,
            NULL::uuid AS document_id,
            t.created_by,
            t.created_at,
            (t.invoice_payment_id IS NULL
             AND t.order_id IS NULL
             AND t.order_payment_id IS NULL
             AND t.order_refund_id IS NULL
             AND NOT EXISTS (SELECT 1 FROM accounting.payout_lines l WHERE l.transaction_id = t.id)) AS can_delete,
            false AS is_baked_into_opening
        FROM accounting.money_value_dates t
        JOIN accounting.money_accounts a ON a.id = t.account_id
        JOIN accounting.references o ON o.id = a.org_id
        UNION ALL
        SELECT
            e.entry_id AS id,
            a.id AS account_id,
            a.title AS account_title,
            a.kind AS account_kind,
            a.iban AS account_iban,
            a.org_id,
            a.organization,
            e.day,
            e.day AS value_day,
            e.tx_kind AS kind,
            e.amount,
            e.category,
            e.reference,
            e.note,
            NULL::uuid AS transfer_pair_id,
            NULL::uuid AS invoice_payment_id,
            NULL::uuid AS order_id,
            e.document_id,
            e.created_by,
            e.created_at,
            false AS can_delete,
            true AS is_baked_into_opening
        FROM accounting.dntrade_money_entries e
        JOIN acct_map a ON a.org_src = e.org_src AND a.kind = e.account_kind
        WHERE e.in_money_accounts;

        -- Unified Expense Ledger View (accounts + direct cash + stock write-offs + imported expenses)
        CREATE OR REPLACE VIEW accounting.expense_ledger AS
        WITH org_accts AS (
            SELECT DISTINCT ON (ma.org_id, ma.kind)
                   ma.id, ma.title, ma.kind, ma.org_id,
                   lower(o.source_id) AS org_src, o.title AS org_title
            FROM accounting.money_accounts ma
            JOIN accounting.references o
              ON o.id = ma.org_id
             AND o.kind = 'organization'
             AND o.source_account = 'valko-dntrade'
             AND o.source_id IS NOT NULL
            WHERE NOT ma.is_archived
            ORDER BY ma.org_id, ma.kind, ma.id
        )
        SELECT
            t.id,
            t.day,
            'account'::text AS source,
            true AS is_account_source,
            true AS counts_in_category_totals,
            a.org_id,
            t.account_id,
            a.title AS account_title,
            o.title AS organization,
            abs(t.amount) AS amount,
            t.reference,
            t.note,
            t.category,
            lower(btrim(coalesce(t.category, ''))) AS category_lower,
            t.expense_category_id,
            t.created_by,
            t.created_at,
            (t.invoice_payment_id IS NULL
             AND t.order_id IS NULL
             AND t.order_payment_id IS NULL
             AND t.order_refund_id IS NULL
             AND NOT EXISTS (SELECT 1 FROM accounting.payout_lines l WHERE l.transaction_id = t.id)) AS can_delete
        FROM accounting.money_transactions t
        JOIN accounting.money_accounts a ON a.id = t.account_id
        JOIN accounting.references o ON o.id = a.org_id
        WHERE t.kind = 'expense'
        UNION ALL
        SELECT
            d.id,
            d.day,
            'direct_cash'::text AS source,
            false AS is_account_source,
            true AS counts_in_category_totals,
            d.org_id,
            NULL::uuid AS account_id,
            'Необоротні кошти (поза касами)'::text AS account_title,
            coalesce(o.title, '')::text AS organization,
            d.amount,
            d.reference,
            d.note,
            d.category,
            lower(btrim(coalesce(d.category, ''))) AS category_lower,
            d.expense_category_id,
            d.created_by,
            d.created_at,
            true AS can_delete
        FROM accounting.direct_expenses d
        LEFT JOIN accounting.references o ON o.id = d.org_id
        UNION ALL
        SELECT
            d.id,
            d.day,
            'stock_writeoff'::text AS source,
            false AS is_account_source,
            false AS counts_in_category_totals,
            d.native_org_id AS org_id,
            NULL::uuid AS account_id,
            'Товар зі складу (собівартість)'::text AS account_title,
            coalesce(d.organization, '')::text AS organization,
            d.total AS amount,
            CASE WHEN d.details->>'reason' = 'owner_draw'
                 THEN 'Списання № ' || coalesce(d.number, d.source_id) || ' · Вилучення власника товаром'
                 ELSE 'Списання № ' || coalesce(d.number, d.source_id) || ' · На потреби магазину'
            END AS reference,
            d.details->>'comment' AS note,
            CASE WHEN d.details->>'reason' = 'owner_draw'
                 THEN '__owner_draw__'
                 ELSE 'Поточні витрати на магазин'
            END AS category,
            CASE WHEN d.details->>'reason' = 'owner_draw'
                 THEN '__owner_draw__'
                 ELSE lower('Поточні витрати на магазин')
            END AS category_lower,
            NULL::uuid AS expense_category_id,
            'Склад'::text AS created_by,
            accounting.parse_doc_timestamp(d.details->>'date', d.day) AS created_at,
            false AS can_delete
        FROM accounting.documents d
        WHERE d.entity_type = 'stockOperation'
          AND d.kind = 'writeOff'
          AND d.status = 'posted'
          AND d.total IS NOT NULL
          AND d.total > 0
          AND (d.details->>'reason') IN ('owner_draw', 'own')
        UNION ALL
        SELECT
            e.document_id AS id,
            e.day,
            'dntrade'::text AS source,
            true AS is_account_source,
            true AS counts_in_category_totals,
            coalesce(a.org_id, e.org_id, org_fb.id) AS org_id,
            a.id AS account_id,
            coalesce(a.title, 'DNTrade')::text AS account_title,
            coalesce(a.org_title, org_direct.title, org_fb.title, e.organization, '')::text AS organization,
            e.expense_amount AS amount,
            e.expense_reference AS reference,
            e.note,
            e.expense_category AS category,
            coalesce(e.expense_category_lower, '') AS category_lower,
            NULL::uuid AS expense_category_id,
            e.created_by,
            e.created_at,
            false AS can_delete
        FROM accounting.dntrade_money_entries e
        LEFT JOIN org_accts a ON a.org_src = e.org_src AND a.kind = e.account_kind
        LEFT JOIN accounting.references org_direct ON org_direct.id = e.org_id
        LEFT JOIN accounting.references org_fb
          ON a.org_id IS NULL
         AND e.org_id IS NULL
         AND e.org_src IS NOT NULL
         AND org_fb.kind = 'organization'
         AND org_fb.source_account = 'valko-dntrade'
         AND org_fb.source_id IS NOT NULL
         AND lower(org_fb.source_id) = e.org_src
        WHERE e.in_expenses;

        -- =====================================================================
        -- 3. Unified Document Payment Status, Partner Open Receivables & Reconciliation Views
        -- =====================================================================
        CREATE OR REPLACE VIEW accounting.document_payment_status AS
        SELECT
            i.id AS document_id,
            i.status,
            CASE WHEN i.status = 'posted' THEN i.paid END AS paid,
            i.due,
            CASE
                WHEN i.due = 0 THEN 'settled'
                WHEN i.paid > 0 THEN 'partial'
                WHEN i.due > 0 THEN 'unpaid'
            END AS payment_status,
            CASE
                WHEN i.status = 'draft' THEN 'drafts'
                WHEN i.kind IN ('out', 'supplierReturn') AND i.due > 0 THEN 'receivable'
                WHEN i.kind IN ('in', 'customerReturn') AND i.due > 0 THEN 'payable'
                WHEN i.due = 0 THEN 'settled'
            END AS queue_bucket,
            (i.kind = 'in' AND i.status = 'posted') AS is_posted_purchase
        FROM accounting.invoice_operations i
        UNION ALL
        SELECT
            dq.id AS document_id,
            'active'::text AS status,
            NULL::numeric AS paid,
            dq.due,
            'unpaid'::text AS payment_status,
            dq.queue_kind AS queue_bucket,
            false AS is_posted_purchase
        FROM accounting.dntrade_queue_documents dq;

        CREATE OR REPLACE VIEW accounting.partner_open_receivables AS
        SELECT
            io.partner_id,
            io.org_id,
            org.title AS organization,
            io.currency,
            'invoice'::text AS item_kind,
            d.id AS item_id,
            coalesce(nullif(d.number, ''), d.source_id) AS number,
            d.day,
            io.total,
            io.paid,
            io.due
        FROM accounting.invoice_operations io
        JOIN accounting.documents d ON d.id = io.id
        JOIN accounting.references org ON org.id = io.org_id
        WHERE io.status = 'posted'
          AND io.kind IN ('out', 'supplierReturn')
        UNION ALL
        SELECT
            ob.partner_id,
            ob.org_id,
            org.title AS organization,
            'UAH'::text AS currency,
            'opening'::text AS item_kind,
            ob.id AS item_id,
            ('Початковий борг #' || ob.position::text) AS number,
            ob.day,
            ob.amount AS total,
            (ob.amount - ob.due) AS paid,
            ob.due
        FROM accounting.partner_opening_balances ob
        JOIN accounting.references org ON org.id = ob.org_id
        WHERE ob.direction = 'receivable'
        UNION ALL
        SELECT
            dpb.partner_id,
            dpb.org_id,
            org.title AS organization,
            dpb.currency,
            'dntrade'::text AS item_kind,
            dpb.org_id AS item_id,
            'Сальдо DNTrade'::text AS number,
            dpb.oldest_day AS day,
            dpb.net_balance AS total,
            0::numeric AS paid,
            dpb.net_balance AS due
        FROM accounting.dntrade_partner_balances dpb
        JOIN accounting.references org ON org.id = dpb.org_id
        WHERE dpb.currency = 'UAH'
          AND dpb.net_balance > 0;

        CREATE OR REPLACE VIEW accounting.partner_reconciliation_entries AS
        -- 1. Confirmed opening balances
        SELECT o.partner_id,
               o.org_id AS org_id,
               org.title AS organization,
               'UAH'::text AS currency,
               o.day,
               10 AS sort_order,
               o.id AS row_id,
               ('Початковий борг (рядок ' || o.position::text || ')')::text AS title,
               CASE WHEN o.direction = 'receivable' THEN o.amount ELSE 0::numeric END AS debit,
               CASE WHEN o.direction = 'payable' THEN o.amount ELSE 0::numeric END AS credit
        FROM accounting.partner_openings o
        JOIN accounting.references org ON org.id = o.org_id

        UNION ALL

        -- 2. Native posted invoices & returns
        SELECT d.native_partner_id AS partner_id,
               d.native_org_id AS org_id,
               coalesce(org.title, nullif(trim(d.organization), ''), '—') AS organization,
               accounting.normalize_currency(d.currency, NULL) AS currency,
               d.day,
               20 AS sort_order,
               d.id AS row_id,
               ((CASE
                   WHEN d.entity_type = 'supplierReturn' THEN 'Повернення постачальнику'
                   WHEN d.entity_type = 'customerReturn' THEN 'Повернення'
                   WHEN d.kind = 'out' THEN 'Видаткова накладна'
                   ELSE 'Прибуткова накладна'
                 END) || ' № ' || coalesce(nullif(d.number, ''), d.source_id))::text AS title,
               CASE WHEN d.kind IN ('out', 'supplierReturn') THEN d.total ELSE 0::numeric END AS debit,
               CASE WHEN d.kind IN ('in', 'customerReturn') THEN d.total ELSE 0::numeric END AS credit
        FROM accounting.documents d
        LEFT JOIN accounting.references org ON org.id = d.native_org_id
        WHERE d.source_account = 'polivalko-native'
          AND d.native_partner_id IS NOT NULL
          AND d.status = 'posted'
          AND d.day IS NOT NULL
          AND d.total IS NOT NULL
          AND ((d.entity_type = 'invoice' AND d.kind IN ('in', 'out'))
               OR (d.entity_type IN ('customerReturn', 'supplierReturn') AND d.kind = d.entity_type))

        UNION ALL

        -- 3. Native payments against posted documents
        SELECT d.native_partner_id AS partner_id,
               d.native_org_id AS org_id,
               coalesce(org.title, nullif(trim(d.organization), ''), '—') AS organization,
               accounting.normalize_currency(d.currency, NULL) AS currency,
               p.day,
               30 AS sort_order,
               p.id AS row_id,
               ('Оплата (' || (CASE WHEN p.method = 'bank' THEN 'банк' WHEN p.method = 'cash' THEN 'каса' WHEN p.method IN ('card', 'terminal') THEN 'картка' ELSE p.method END)
                || ') за '
                || (CASE
                      WHEN d.entity_type = 'supplierReturn' THEN 'поверненням постачальнику'
                      WHEN d.entity_type = 'customerReturn' THEN 'поверненням'
                      WHEN d.kind = 'out' THEN 'видатковою'
                      ELSE 'прибутковою'
                    END)
                || ' № ' || coalesce(nullif(d.number, ''), d.source_id)
                || CASE WHEN nullif(trim(coalesce(p.reference, '')), '') IS NOT NULL THEN ' · ' || trim(p.reference) ELSE '' END)::text AS title,
               CASE WHEN d.kind IN ('in', 'customerReturn') THEN p.amount ELSE 0::numeric END AS debit,
               CASE WHEN d.kind IN ('out', 'supplierReturn') THEN p.amount ELSE 0::numeric END AS credit
        FROM accounting.invoice_payments p
        JOIN accounting.documents d ON d.id = p.document_id
        LEFT JOIN accounting.references org ON org.id = d.native_org_id
        WHERE d.source_account = 'polivalko-native'
          AND d.native_partner_id IS NOT NULL
          AND d.status = 'posted'
          AND ((d.entity_type = 'invoice' AND d.kind IN ('in', 'out'))
               OR (d.entity_type IN ('customerReturn', 'supplierReturn') AND d.kind = d.entity_type))

        UNION ALL

        -- 4. Native payments against opening balances
        SELECT o.partner_id,
               o.org_id AS org_id,
               org.title AS organization,
               'UAH'::text AS currency,
               p.day,
               31 AS sort_order,
               p.id AS row_id,
               ('Оплата (' || (CASE WHEN p.method = 'bank' THEN 'банк' WHEN p.method = 'cash' THEN 'каса' WHEN p.method IN ('card', 'terminal') THEN 'картка' ELSE p.method END)
                || ') початкового боргу'
                || CASE WHEN nullif(trim(coalesce(p.reference, '')), '') IS NOT NULL THEN ' · ' || trim(p.reference) ELSE '' END)::text AS title,
               CASE WHEN o.direction = 'payable' THEN p.amount ELSE 0::numeric END AS debit,
               CASE WHEN o.direction = 'receivable' THEN p.amount ELSE 0::numeric END AS credit
        FROM accounting.invoice_payments p
        JOIN accounting.partner_openings o ON o.id = p.opening_id
        JOIN accounting.references org ON org.id = o.org_id

        UNION ALL

        -- 5. Gift certificate redemptions on posted native outgoing invoices
        SELECT d.native_partner_id AS partner_id,
               d.native_org_id AS org_id,
               coalesce(org.title, nullif(trim(d.organization), ''), '—') AS organization,
               accounting.normalize_currency(d.currency, NULL) AS currency,
               coalesce(d.day, (g.redeemed_at AT TIME ZONE 'Europe/Kyiv')::date) AS day,
               35 AS sort_order,
               g.id AS row_id,
               ('Оплата сертифікатом ' || gc.code || ' за видатковою № ' || coalesce(nullif(d.number, ''), d.source_id))::text AS title,
               0::numeric AS debit,
               g.amount AS credit
        FROM accounting.gift_certificate_redemptions g
        JOIN accounting.gift_certificates gc ON gc.id = g.certificate_id
        JOIN accounting.documents d ON d.id = g.sale_document_id
        LEFT JOIN accounting.references org ON org.id = d.native_org_id
        WHERE d.source_account = 'polivalko-native'
          AND d.native_partner_id IS NOT NULL
          AND d.status = 'posted'
          AND d.entity_type = 'invoice'
          AND d.kind = 'out'

        UNION ALL

        -- 6a. External active/posted settlement documents resolved via partner_ref
        SELECT coalesce(pa.merged_into, pa.id) AS partner_id,
               org.id AS org_id,
               coalesce(org.title, nullif(trim(doc.organization), ''), '—') AS organization,
               accounting.normalize_currency(doc.currency, NULL) AS currency,
               doc.day,
               CASE WHEN doc.entity_type IN ('bankPayment', 'cashOrder') THEN 30 ELSE 20 END AS sort_order,
               doc.id AS row_id,
               ((CASE
                   WHEN doc.entity_type = 'supplierReturn'
                        OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'back_from_provider')
                   THEN 'Повернення постачальнику'
                   WHEN doc.entity_type = 'customerReturn' THEN 'Повернення'
                   WHEN doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Видаткова накладна'
                   WHEN doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming') THEN 'Прибуткова накладна'
                   WHEN doc.entity_type = 'bankPayment' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Банківський платіж (вихідний)'
                   WHEN doc.entity_type = 'bankPayment' THEN 'Банківський платіж (вхідний)'
                   WHEN doc.entity_type = 'cashOrder' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Видатковий касовий ордер'
                   ELSE 'Прибутковий касовий ордер'
                 END) || ' № ' || coalesce(nullif(doc.number, ''), doc.source_id))::text AS title,
               CASE
                   WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider'))
                        OR doc.entity_type = 'supplierReturn'
                        OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'out')
                   THEN abs(doc.total)
                   ELSE 0::numeric
               END AS debit,
               CASE
                   WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming'))
                        OR doc.entity_type = 'customerReturn'
                        OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'in')
                   THEN abs(doc.total)
                   ELSE 0::numeric
               END AS credit
        FROM accounting.partners pa
        JOIN accounting.documents doc
          ON doc.source_account = pa.source_account
         AND lower(doc.partner_ref) = lower(pa.source_id)
        LEFT JOIN accounting.references org
          ON org.kind = 'organization'
         AND org.source_account = doc.source_account
         AND nullif(doc.organization_id, '') IS NOT NULL
         AND lower(org.source_id) = lower(doc.organization_id)
        WHERE pa.source_account <> 'polivalko-native'
          AND doc.native_partner_id IS NULL
          AND doc.day IS NOT NULL
          AND doc.total IS NOT NULL
          AND (
              SELECT count(*)
              FROM accounting.partners p2
              WHERE p2.source_account = pa.source_account
                AND lower(p2.source_id) = lower(pa.source_id)
          ) = 1
          AND lower(btrim(coalesce(nullif(btrim(doc.status), ''), doc.details->>'status', ''))) IN ('active', 'posted', 'активний', 'активна')
          AND ((doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming', 'out', 'back_from_provider'))
               OR doc.entity_type IN ('supplierReturn', 'customerReturn')
               OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) IN ('in', 'out')))
          AND NOT (
              lower(btrim(coalesce(doc.currency, ''))) IN ('', '980', 'uah')
              AND EXISTS (
                  SELECT 1
                  FROM accounting.partner_openings po
                  JOIN accounting.references po_org ON po_org.id = po.org_id
                  WHERE po.partner_id = coalesce(pa.merged_into, pa.id)
                    AND doc.day <= po.day
                    AND (
                        (org.id IS NOT NULL AND po.org_id = org.id)
                        OR lower(btrim(po_org.title)) = lower(btrim(coalesce(org.title, doc.organization, '')))
                    )
              )
          )

        UNION ALL

        -- 6b. External active/posted settlement documents with explicit native_partner_id
        SELECT doc.native_partner_id AS partner_id,
               org.id AS org_id,
               coalesce(org.title, nullif(trim(doc.organization), ''), '—') AS organization,
               accounting.normalize_currency(doc.currency, NULL) AS currency,
               doc.day,
               CASE WHEN doc.entity_type IN ('bankPayment', 'cashOrder') THEN 30 ELSE 20 END AS sort_order,
               doc.id AS row_id,
               ((CASE
                   WHEN doc.entity_type = 'supplierReturn'
                        OR (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'back_from_provider')
                   THEN 'Повернення постачальнику'
                   WHEN doc.entity_type = 'customerReturn' THEN 'Повернення'
                   WHEN doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Видаткова накладна'
                   WHEN doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming') THEN 'Прибуткова накладна'
                   WHEN doc.entity_type = 'bankPayment' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Банківський платіж (вихідний)'
                   WHEN doc.entity_type = 'bankPayment' THEN 'Банківський платіж (вхідний)'
                   WHEN doc.entity_type = 'cashOrder' AND lower(coalesce(doc.kind, '')) = 'out' THEN 'Видатковий касовий ордер'
                   ELSE 'Прибутковий касовий ордер'
                 END) || ' № ' || coalesce(nullif(doc.number, ''), doc.source_id))::text AS title,
               CASE
                   WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider'))
                        OR doc.entity_type = 'supplierReturn'
                        OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'out')
                   THEN abs(doc.total)
                   ELSE 0::numeric
               END AS debit,
               CASE
                   WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming'))
                        OR doc.entity_type = 'customerReturn'
                        OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'in')
                   THEN abs(doc.total)
                   ELSE 0::numeric
               END AS credit
        FROM accounting.documents doc
        LEFT JOIN accounting.references org
          ON org.kind = 'organization'
         AND org.source_account = doc.source_account
         AND nullif(doc.organization_id, '') IS NOT NULL
         AND lower(org.source_id) = lower(doc.organization_id)
        WHERE doc.source_account <> 'polivalko-native'
          AND doc.native_partner_id IS NOT NULL
          AND doc.day IS NOT NULL
          AND doc.total IS NOT NULL
          AND lower(btrim(coalesce(nullif(btrim(doc.status), ''), doc.details->>'status', ''))) IN ('active', 'posted', 'активний', 'активна')
          AND ((doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming', 'out', 'back_from_provider'))
               OR doc.entity_type IN ('supplierReturn', 'customerReturn')
               OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) IN ('in', 'out')))
          AND NOT (
              lower(btrim(coalesce(doc.currency, ''))) IN ('', '980', 'uah')
              AND EXISTS (
                  SELECT 1
                  FROM accounting.partner_openings po
                  JOIN accounting.references po_org ON po_org.id = po.org_id
                  WHERE po.partner_id = doc.native_partner_id
                    AND doc.day <= po.day
                    AND (
                        (org.id IS NOT NULL AND po.org_id = org.id)
                        OR lower(btrim(po_org.title)) = lower(btrim(coalesce(org.title, doc.organization, '')))
                    )
              )
          );

        -- =====================================================================
        -- 4. Enrich purchase_lines, product_document_lines & product_last_costs
        -- =====================================================================
        ALTER TABLE accounting.purchase_lines
            ADD COLUMN IF NOT EXISTS catalog_product_id uuid NULL,
            ADD COLUMN IF NOT EXISTS partner_id uuid NULL,
            ADD COLUMN IF NOT EXISTS is_posted boolean NOT NULL DEFAULT false,
            ADD COLUMN IF NOT EXISTS effective_unit_cost numeric(18,2) NULL;

        CREATE INDEX IF NOT EXISTS ix_purchase_lines_catalog_product
            ON accounting.purchase_lines (catalog_product_id, day DESC NULLS LAST, document_id DESC, position DESC)
            WHERE catalog_product_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_purchase_lines_unresolved_code
            ON accounting.purchase_lines (external_code)
            WHERE catalog_product_id IS NULL AND external_code IS NOT NULL;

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
            v_partner_id uuid;
            v_is_posted boolean;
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
                v_uah := lower(coalesce(NEW.currency, '')) IN ('uah', '980', '')
                     AND coalesce(lower(NEW.details->>'currency_iso'), 'uah') IN ('uah', '980', '');
                v_extras := NEW.details->>'extra_costs';
                v_extras_ok := v_extras IS NULL
                     OR v_extras IN ('[]', '{}')
                     OR coalesce(accounting.stock_number(v_extras) = 0, false);
                v_partner_key := coalesce(NEW.native_partner_id::text, nullif(NEW.partner_ref, ''), NEW.details#>>'{partner,external_id}');
                v_raw_partner_title := NEW.details#>>'{partner,title}';
                v_is_posted := CASE
                    WHEN NEW.source_account = 'polivalko-native' THEN NEW.status = 'posted'
                    ELSE v_loaded = '1' AND (v_new_mode = 2 OR lower(coalesce(NEW.status, '')) IN ('active', 'активна', 'активний', 'posted'))
                END;

                IF NEW.native_partner_id IS NOT NULL THEN
                    SELECT coalesce(p.merged_into, p.id) INTO v_partner_id
                    FROM accounting.partners p
                    WHERE p.id = NEW.native_partner_id;
                    v_partner_id := coalesce(v_partner_id, NEW.native_partner_id);
                ELSIF NEW.partner_ref IS NOT NULL THEN
                    SELECT coalesce(p.merged_into, p.id) INTO v_partner_id
                    FROM accounting.partners p
                    WHERE p.source_account = NEW.source_account
                      AND p.source_id IS NOT NULL
                      AND lower(p.source_id) = lower(NEW.partner_ref)
                    LIMIT 1;
                END IF;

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
                    native_partner_id, partner_ref, partner_key, partner_title, raw_partner_title,
                    catalog_product_id, partner_id, is_posted, effective_unit_cost
                )
                SELECT NEW.id, rl.position, NEW.number, NEW.day, NEW.source_account, NEW.entity_type, NEW.kind, NEW.status,
                       v_org_key, rl.store_key, rl.product_key, rl.product_ref, rl.external_code, rl.unit_key,
                       v_doc_stamp, v_loaded, rl.qty, rl.amount, rl.unit_price, v_uah, (v_new_mode = 2),
                       (v_uah AND df.total_matches AND df.cost_lines_ok AND v_extras_ok),
                       (v_uah AND df.total_matches AND df.receipt_lines_ok),
                       NEW.native_partner_id, NEW.partner_ref, v_partner_key, NEW.partner_title, v_raw_partner_title,
                       coalesce(
                           CASE WHEN NEW.source_account = 'polivalko-native' AND accounting.is_uuid_text(rl.product_ref)
                                THEN rl.product_ref::uuid END,
                           cp.id
                       ),
                       v_partner_id,
                       v_is_posted,
                       CASE
                           WHEN rl.qty > 0 AND rl.amount > 0 THEN round(rl.amount / rl.qty, 2)
                           WHEN rl.unit_price > 0 THEN round(rl.unit_price, 2)
                       END
                FROM raw_lines rl
                CROSS JOIN doc_flags df
                LEFT JOIN LATERAL (
                    SELECT cprod.id
                    FROM catalog.products cprod
                    WHERE NEW.source_account <> 'polivalko-native'
                      AND (
                          (nullif(rl.external_code, '') IS NOT NULL AND lower(cprod.navkolo_id) IN ('dntrade-code:' || rl.external_code, rl.external_code))
                          OR (nullif(rl.product_ref, '') IS NOT NULL AND lower(cprod.navkolo_id) = rl.product_ref)
                      )
                    LIMIT 1
                ) cp ON NEW.source_account <> 'polivalko-native'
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
                    raw_partner_title = EXCLUDED.raw_partner_title,
                    catalog_product_id = EXCLUDED.catalog_product_id,
                    partner_id = EXCLUDED.partner_id,
                    is_posted = EXCLUDED.is_posted,
                    effective_unit_cost = EXCLUDED.effective_unit_cost;
            END IF;

            RETURN NULL;
        END $$;

        -- Backfill enriched columns on existing accounting.purchase_lines
        UPDATE accounting.purchase_lines pl
        SET
            catalog_product_id = coalesce(
                CASE WHEN pl.source_account = 'polivalko-native' AND accounting.is_uuid_text(pl.product_ref)
                     THEN pl.product_ref::uuid END,
                cp_code.id,
                cp_ref.id
            ),
            partner_id = coalesce(
                pt_nat_m.id,
                pl.native_partner_id,
                pt_ext.id
            ),
            is_posted = CASE
                WHEN pl.source_account = 'polivalko-native' THEN pl.doc_status = 'posted'
                ELSE pl.loaded = '1' AND (pl.cost_eligible OR lower(coalesce(pl.doc_status, '')) IN ('active', 'активна', 'активний', 'posted'))
            END,
            effective_unit_cost = CASE
                WHEN pl.qty > 0 AND pl.amount > 0 THEN round(pl.amount / pl.qty, 2)
                WHEN pl.unit_price > 0 THEN round(pl.unit_price, 2)
            END
        FROM accounting.purchase_lines src
        LEFT JOIN catalog.products cp_code
          ON src.source_account <> 'polivalko-native'
         AND nullif(src.external_code, '') IS NOT NULL
         AND lower(cp_code.navkolo_id) = 'dntrade-code:' || src.external_code
        LEFT JOIN catalog.products cp_ref
          ON src.source_account <> 'polivalko-native'
         AND cp_code.id IS NULL
         AND nullif(src.product_ref, '') IS NOT NULL
         AND lower(cp_ref.navkolo_id) = src.product_ref
        LEFT JOIN accounting.partners pt_nat ON src.native_partner_id IS NOT NULL AND pt_nat.id = src.native_partner_id
        LEFT JOIN accounting.partners pt_nat_m ON pt_nat_m.id = pt_nat.merged_into
        LEFT JOIN LATERAL (
            SELECT coalesce(ep.merged_into, ep.id) AS id
            FROM accounting.partners ep
            WHERE ep.source_account = src.source_account
              AND ep.source_id IS NOT NULL
              AND lower(ep.source_id) = lower(src.partner_ref)
            LIMIT 1
        ) pt_ext ON src.native_partner_id IS NULL AND src.partner_ref IS NOT NULL
        WHERE pl.document_id = src.document_id
          AND pl.position = src.position;

        CREATE OR REPLACE VIEW accounting.purchase_lines_unified AS
        SELECT
            pl.document_id,
            pl.position,
            pl.doc_number,
            pl.day,
            pl.source_account,
            pl.entity_type,
            pl.kind,
            pl.doc_status,
            pl.doc_stamp,
            pl.loaded,
            pl.qty,
            pl.amount,
            pl.unit_price,
            pl.effective_unit_cost,
            pl.uah,
            pl.cost_eligible,
            pl.cost_ok,
            pl.receipt_ok,
            pl.is_posted,
            pl.catalog_product_id AS product_id,
            coalesce(pt_merged.id, pt_direct.id) AS partner_id,
            coalesce(
                nullif(btrim(coalesce(pt_merged.title, pt_direct.title)), ''),
                nullif(btrim(pl.partner_title), ''),
                nullif(btrim(pl.raw_partner_title), '')
            ) AS supplier_name,
            coalesce(pt_merged.title, pt_direct.title) AS partner_title
        FROM accounting.purchase_lines pl
        LEFT JOIN accounting.partners pt_direct ON pt_direct.id = pl.partner_id
        LEFT JOIN accounting.partners pt_merged ON pt_merged.id = pt_direct.merged_into;

        -- Upgrade accounting.product_document_lines with catalog_product_id, cascade delete & UPDATE trigger
        ALTER TABLE accounting.product_document_lines
            ADD COLUMN IF NOT EXISTS catalog_product_id uuid NULL,
            ADD COLUMN IF NOT EXISTS product_code text NULL;

        ALTER TABLE accounting.product_document_lines
            DROP CONSTRAINT IF EXISTS product_document_lines_document_id_fkey,
            ADD CONSTRAINT product_document_lines_document_id_fkey
                FOREIGN KEY (document_id) REFERENCES accounting.documents(id) ON DELETE CASCADE;

        CREATE INDEX IF NOT EXISTS ix_product_document_lines_catalog_product
            ON accounting.product_document_lines (catalog_product_id, document_id)
            WHERE catalog_product_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_product_document_lines_unresolved_ref
            ON accounting.product_document_lines (product_ref)
            WHERE catalog_product_id IS NULL;

        CREATE INDEX IF NOT EXISTS ix_product_document_lines_unresolved_code
            ON accounting.product_document_lines (product_code)
            WHERE catalog_product_id IS NULL AND product_code IS NOT NULL;

        CREATE OR REPLACE FUNCTION accounting.resolve_product_document_line()
        RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW.catalog_product_id IS NULL THEN
                IF accounting.is_uuid_text(NEW.product_ref) THEN
                    NEW.catalog_product_id := NEW.product_ref::uuid;
                ELSE
                    SELECT cp.id INTO NEW.catalog_product_id
                    FROM catalog.products cp
                    WHERE (NEW.product_code IS NOT NULL AND lower(cp.navkolo_id) IN ('dntrade-code:' || NEW.product_code, NEW.product_code))
                       OR (NEW.product_ref IS NOT NULL AND lower(cp.navkolo_id) IN (NEW.product_ref, 'dntrade-code:' || NEW.product_ref))
                    LIMIT 1;
                END IF;
            END IF;
            RETURN NEW;
        END $$;

        DROP TRIGGER IF EXISTS resolve_product_document_line_before_insert ON accounting.product_document_lines;
        CREATE TRIGGER resolve_product_document_line_before_insert
            BEFORE INSERT ON accounting.product_document_lines
            FOR EACH ROW
            EXECUTE FUNCTION accounting.resolve_product_document_line();

        CREATE OR REPLACE FUNCTION accounting.index_document_lines()
        RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP = 'UPDATE' THEN
                DELETE FROM accounting.product_document_lines WHERE document_id = NEW.id;
            END IF;

            IF jsonb_typeof(NEW.details->'products') = 'array' THEN
                INSERT INTO accounting.product_document_lines (document_id, position, source_account, product_ref, product_code, catalog_product_id)
                SELECT
                    NEW.id,
                    t.n::int,
                    NEW.source_account,
                    coalesce(nullif(lower(t.p#>>'{product,id}'), ''), nullif(lower(t.p#>>'{product,code}'), '')),
                    nullif(lower(t.p#>>'{product,code}'), ''),
                    coalesce(
                        CASE WHEN NEW.source_account = 'polivalko-native' AND accounting.is_uuid_text(t.p#>>'{product,id}')
                             THEN (t.p#>>'{product,id}')::uuid END,
                        cp.id
                    )
                FROM jsonb_array_elements(NEW.details->'products') WITH ORDINALITY AS t(p, n)
                LEFT JOIN LATERAL (
                    SELECT cprod.id
                    FROM catalog.products cprod
                    WHERE NEW.source_account <> 'polivalko-native'
                      AND (
                          (nullif(t.p#>>'{product,code}', '') IS NOT NULL
                           AND lower(cprod.navkolo_id) IN ('dntrade-code:' || lower(t.p#>>'{product,code}'), lower(t.p#>>'{product,code}')))
                          OR (nullif(t.p#>>'{product,id}', '') IS NOT NULL
                              AND lower(cprod.navkolo_id) IN (lower(t.p#>>'{product,id}'), 'dntrade-code:' || lower(t.p#>>'{product,id}')))
                      )
                    LIMIT 1
                ) cp ON NEW.source_account <> 'polivalko-native'
                WHERE coalesce(nullif(t.p#>>'{product,id}', ''), nullif(t.p#>>'{product,code}', '')) IS NOT NULL
                ON CONFLICT (document_id, position) DO UPDATE SET
                    source_account = EXCLUDED.source_account,
                    product_ref = EXCLUDED.product_ref,
                    product_code = EXCLUDED.product_code,
                    catalog_product_id = EXCLUDED.catalog_product_id;
            END IF;

            RETURN NEW;
        END $$;

        DROP TRIGGER IF EXISTS register_product_lines ON accounting.documents;
        CREATE TRIGGER register_product_lines
            AFTER INSERT OR UPDATE OF details ON accounting.documents
            FOR EACH ROW
            EXECUTE FUNCTION accounting.index_document_lines();

        -- Backfill catalog_product_id on existing accounting.product_document_lines
        UPDATE accounting.product_document_lines l
        SET catalog_product_id = l.product_ref::uuid
        WHERE l.catalog_product_id IS NULL
          AND l.source_account = 'polivalko-native'
          AND accounting.is_uuid_text(l.product_ref);

        UPDATE accounting.product_document_lines l
        SET catalog_product_id = cp.id
        FROM catalog.products cp
        WHERE l.catalog_product_id IS NULL
          AND l.source_account <> 'polivalko-native'
          AND lower(cp.navkolo_id) IN (l.product_ref, 'dntrade-code:' || l.product_ref);

        WITH resolved_ext AS (
            SELECT l.document_id,
                   l.position,
                   lower(nullif(btrim(d.details->'products'->(l.position - 1)->'product'->>'code'), '')) AS prod_code,
                   cp.id AS prod_id
            FROM accounting.product_document_lines l
            JOIN accounting.documents d ON d.id = l.document_id
            LEFT JOIN catalog.products cp
              ON nullif(btrim(d.details->'products'->(l.position - 1)->'product'->>'code'), '') IS NOT NULL
             AND lower(cp.navkolo_id) = 'dntrade-code:' || lower(btrim(d.details->'products'->(l.position - 1)->'product'->>'code'))
            WHERE l.catalog_product_id IS NULL
              AND l.source_account <> 'polivalko-native'
              AND jsonb_typeof(d.details->'products') = 'array'
        )
        UPDATE accounting.product_document_lines l
        SET product_code = r.prod_code,
            catalog_product_id = r.prod_id
        FROM resolved_ext r
        WHERE l.document_id = r.document_id
          AND l.position = r.position
          AND (r.prod_code IS NOT NULL OR r.prod_id IS NOT NULL);

        -- Upgrade sync_document_product_costs() to also derive unit cost from total/quantity when price is omitted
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

                IF TG_OP = 'DELETE' AND jsonb_typeof(OLD.details->'products') = 'array' THEN
                    IF OLD.source_account = 'polivalko-native' THEN
                        SELECT array_agg(DISTINCT cp.id) INTO v_part
                        FROM jsonb_array_elements(OLD.details->'products') AS item
                        JOIN catalog.products cp
                          ON accounting.is_uuid_text(item#>>'{product,id}')
                         AND cp.id = (item#>>'{product,id}')::uuid;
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
                    WITH parsed AS (
                        SELECT t.pos::int AS pos,
                               cp.id AS product_id,
                               CASE
                                   WHEN accounting.stock_number(t.item->>'price') > 0 THEN round(accounting.stock_number(t.item->>'price'), 2)
                                   WHEN accounting.stock_number(t.item->>'quantity') > 0 AND accounting.stock_number(t.item->>'total') > 0
                                        THEN round(accounting.stock_number(t.item->>'total') / accounting.stock_number(t.item->>'quantity'), 2)
                               END AS unit_price
                        FROM jsonb_array_elements(NEW.details->'products') WITH ORDINALITY AS t(item, pos)
                        JOIN catalog.products cp
                          ON accounting.is_uuid_text(t.item#>>'{product,id}')
                         AND cp.id = (t.item#>>'{product,id}')::uuid
                    ),
                    inserted AS (
                        INSERT INTO accounting.product_cost_entries (document_id, position, product_id, day, priority, price, source_account)
                        SELECT NEW.id, p.pos, p.product_id, NEW.day, v_new_priority, p.unit_price, NEW.source_account
                        FROM parsed p
                        WHERE p.unit_price > 0 AND p.unit_price < 10000000000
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
                    WITH parsed AS (
                        SELECT t.pos::int AS pos,
                               cp.id AS product_id,
                               CASE
                                   WHEN accounting.stock_number(t.item->>'price') > 0 THEN round(accounting.stock_number(t.item->>'price'), 2)
                                   WHEN accounting.stock_number(t.item->>'quantity') > 0 AND accounting.stock_number(t.item->>'total') > 0
                                        THEN round(accounting.stock_number(t.item->>'total') / accounting.stock_number(t.item->>'quantity'), 2)
                               END AS unit_price
                        FROM jsonb_array_elements(NEW.details->'products') WITH ORDINALITY AS t(item, pos)
                        JOIN catalog.products cp
                          ON nullif(t.item#>>'{product,code}', '') IS NOT NULL
                         AND cp.navkolo_id = 'dntrade-code:' || (t.item#>>'{product,code}')
                    ),
                    inserted AS (
                        INSERT INTO accounting.product_cost_entries (document_id, position, product_id, day, priority, price, source_account)
                        SELECT NEW.id, p.pos, p.product_id, NEW.day, v_new_priority, p.unit_price, NEW.source_account
                        FROM parsed p
                        WHERE p.unit_price > 0 AND p.unit_price < 10000000000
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

        -- =====================================================================
        -- 5. Late-Link Backfill Triggers (references, partners, catalog.products)
        --    Ensures indexed UUID columns stay populated regardless of insert order.
        -- =====================================================================
        CREATE OR REPLACE FUNCTION accounting.sync_reference_ledger_links()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_src_lower text;
        BEGIN
            v_src_lower := lower(nullif(btrim(NEW.source_id), ''));
            IF v_src_lower IS NULL THEN
                RETURN NULL;
            END IF;

            IF NEW.kind = 'organization' THEN
                UPDATE accounting.sales_ledger
                SET org_id = NEW.id
                WHERE org_id IS NULL
                  AND source_account = NEW.source_account
                  AND org_src = v_src_lower;

                IF NEW.source_account = 'valko-dntrade' THEN
                    UPDATE accounting.dntrade_money_entries
                    SET org_id = NEW.id
                    WHERE org_id IS NULL
                      AND org_src = v_src_lower;
                END IF;
            ELSIF NEW.kind = 'store' THEN
                UPDATE accounting.sales_ledger
                SET store_id = NEW.id
                WHERE store_id IS NULL
                  AND source_account = NEW.source_account
                  AND EXISTS (SELECT 1 FROM unnest(store_ids) sid WHERE lower(sid) = v_src_lower);

                IF NEW.source_account = 'valko-dntrade' THEN
                    UPDATE accounting.dntrade_money_entries
                    SET store_id = NEW.id
                    WHERE store_id IS NULL
                      AND EXISTS (SELECT 1 FROM unnest(store_ids) sid WHERE lower(sid) = v_src_lower);
                END IF;
            END IF;

            RETURN NULL;
        END $$;

        DROP TRIGGER IF EXISTS sync_reference_links ON accounting.references;
        CREATE TRIGGER sync_reference_links
            AFTER INSERT OR UPDATE OF source_id ON accounting.references
            FOR EACH ROW
            EXECUTE FUNCTION accounting.sync_reference_ledger_links();

        CREATE OR REPLACE FUNCTION accounting.sync_partner_ledger_links()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_canonical_id uuid;
            v_src_lower text;
        BEGIN
            v_canonical_id := coalesce(NEW.merged_into, NEW.id);
            v_src_lower := lower(nullif(btrim(NEW.source_id), ''));

            IF v_src_lower IS NOT NULL THEN
                UPDATE accounting.sales_ledger
                SET partner_id = v_canonical_id
                WHERE partner_id IS NULL
                  AND source_account = NEW.source_account
                  AND partner_ref_lower = v_src_lower;

                UPDATE accounting.purchase_lines
                SET partner_id = v_canonical_id
                WHERE partner_id IS NULL
                  AND source_account = NEW.source_account
                  AND partner_ref IS NOT NULL
                  AND lower(partner_ref) = v_src_lower;
            END IF;

            IF TG_OP = 'UPDATE' AND NEW.merged_into IS DISTINCT FROM OLD.merged_into THEN
                UPDATE accounting.sales_ledger
                SET partner_id = v_canonical_id
                WHERE partner_id = NEW.id
                   OR (OLD.merged_into IS NOT NULL AND partner_id = OLD.merged_into AND partner_ref_lower = v_src_lower);

                UPDATE accounting.purchase_lines
                SET partner_id = v_canonical_id
                WHERE partner_id = NEW.id
                   OR (OLD.merged_into IS NOT NULL AND partner_id = OLD.merged_into AND partner_ref IS NOT NULL AND lower(partner_ref) = v_src_lower);
            END IF;

            RETURN NULL;
        END $$;

        DROP TRIGGER IF EXISTS sync_partner_links ON accounting.partners;
        CREATE TRIGGER sync_partner_links
            AFTER INSERT OR UPDATE OF source_id, merged_into ON accounting.partners
            FOR EACH ROW
            EXECUTE FUNCTION accounting.sync_partner_ledger_links();

        CREATE OR REPLACE FUNCTION accounting.sync_product_ledger_links()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_nav_lower text;
            v_code_lower text;
        BEGIN
            v_nav_lower := lower(nullif(btrim(NEW.navkolo_id), ''));
            IF v_nav_lower IS NULL THEN
                RETURN NULL;
            END IF;

            IF left(v_nav_lower, 13) = 'dntrade-code:' THEN
                v_code_lower := substring(v_nav_lower FROM 14);
            ELSE
                v_code_lower := v_nav_lower;
            END IF;

            IF v_code_lower <> '' THEN
                UPDATE accounting.sales_ledger_lines
                SET product_id = NEW.id
                WHERE product_id IS NULL
                  AND product_code IS NOT NULL
                  AND lower(product_code) = v_code_lower;

                UPDATE accounting.purchase_lines
                SET catalog_product_id = NEW.id
                WHERE catalog_product_id IS NULL
                  AND (external_code = v_code_lower OR product_ref = v_nav_lower);

                UPDATE accounting.product_document_lines
                SET catalog_product_id = NEW.id
                WHERE catalog_product_id IS NULL
                  AND (product_ref IN (v_nav_lower, v_code_lower) OR product_code = v_code_lower);
            END IF;

            RETURN NULL;
        END $$;

        DROP TRIGGER IF EXISTS sync_product_links ON catalog.products;
        CREATE TRIGGER sync_product_links
            AFTER INSERT OR UPDATE OF navkolo_id ON catalog.products
            FOR EACH ROW
            EXECUTE FUNCTION accounting.sync_product_ledger_links();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER IF EXISTS sync_product_links ON catalog.products;
        DROP FUNCTION IF EXISTS accounting.sync_product_ledger_links();

        DROP TRIGGER IF EXISTS sync_partner_links ON accounting.partners;
        DROP FUNCTION IF EXISTS accounting.sync_partner_ledger_links();

        DROP TRIGGER IF EXISTS sync_reference_links ON accounting.references;
        DROP FUNCTION IF EXISTS accounting.sync_reference_ledger_links();

        DROP TRIGGER IF EXISTS resolve_product_document_line_before_insert ON accounting.product_document_lines;
        DROP FUNCTION IF EXISTS accounting.resolve_product_document_line();

        DROP VIEW IF EXISTS accounting.purchase_lines_unified;
        DROP VIEW IF EXISTS accounting.partner_reconciliation_entries;
        DROP VIEW IF EXISTS accounting.partner_open_receivables;
        DROP VIEW IF EXISTS accounting.document_payment_status;
        DROP VIEW IF EXISTS accounting.expense_ledger;
        DROP VIEW IF EXISTS accounting.money_ledger;
        DROP VIEW IF EXISTS accounting.pos_cash_ledger;
        DROP VIEW IF EXISTS accounting.sales_lines_view;
        DROP VIEW IF EXISTS accounting.pos_sales_view;

        DROP TRIGGER IF EXISTS maintain_sales_ledger ON accounting.documents;
        DROP FUNCTION IF EXISTS accounting.sync_sales_ledger();
        DROP TABLE IF EXISTS accounting.sales_ledger_lines;
        DROP TABLE IF EXISTS accounting.sales_ledger;

        DROP INDEX IF EXISTS accounting.ix_product_document_lines_unresolved_code;
        DROP INDEX IF EXISTS accounting.ix_product_document_lines_unresolved_ref;
        DROP INDEX IF EXISTS accounting.ix_product_document_lines_catalog_product;
        ALTER TABLE accounting.product_document_lines
            DROP CONSTRAINT IF EXISTS product_document_lines_document_id_fkey,
            ADD CONSTRAINT product_document_lines_document_id_fkey
                FOREIGN KEY (document_id) REFERENCES accounting.documents(id),
            DROP COLUMN IF EXISTS product_code,
            DROP COLUMN IF EXISTS catalog_product_id;

        DROP INDEX IF EXISTS accounting.ix_purchase_lines_unresolved_code;
        DROP INDEX IF EXISTS accounting.ix_purchase_lines_catalog_product;
        ALTER TABLE accounting.purchase_lines
            DROP COLUMN IF EXISTS effective_unit_cost,
            DROP COLUMN IF EXISTS is_posted,
            DROP COLUMN IF EXISTS partner_id,
            DROP COLUMN IF EXISTS catalog_product_id;

        DROP INDEX IF EXISTS accounting.ix_dntrade_money_entries_unresolved_org;
        DROP INDEX IF EXISTS accounting.ix_dntrade_money_entries_pos_cash;
        ALTER TABLE accounting.dntrade_money_entries
            DROP COLUMN IF EXISTS cash_order_reason,
            DROP COLUMN IF EXISTS cash_order_kind,
            DROP COLUMN IF EXISTS is_cash_order,
            DROP COLUMN IF EXISTS is_uah,
            DROP COLUMN IF EXISTS store_ids,
            DROP COLUMN IF EXISTS store_id,
            DROP COLUMN IF EXISTS org_id;

        DROP FUNCTION IF EXISTS accounting.classify_sales_document(text, text, text, text, date, numeric, jsonb);
        DROP FUNCTION IF EXISTS accounting.parse_doc_timestamp(text, date);
        DROP FUNCTION IF EXISTS accounting.normalize_currency(text, text);
        DROP FUNCTION IF EXISTS accounting.extract_parent_ref(text, jsonb);
        DROP FUNCTION IF EXISTS accounting.is_uuid_text(text);
        """);
}
