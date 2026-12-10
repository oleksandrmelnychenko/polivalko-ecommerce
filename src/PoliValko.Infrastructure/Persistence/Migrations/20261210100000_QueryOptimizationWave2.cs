using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261210100000_QueryOptimizationWave2")]
public sealed class QueryOptimizationWave2 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE EXTENSION IF NOT EXISTS pg_trgm;

        -- =====================================================================
        -- 1. Drop redundant indexes & add high-impact indexes across all schemas
        -- =====================================================================
        DROP INDEX IF EXISTS accounting.ix_partners_source_lower_id;
        DROP INDEX IF EXISTS price_benchmarks.ix_product_competitor_links_product_id;

        -- Catalog & POS barcode/SKU indexes
        CREATE INDEX IF NOT EXISTS ix_products_visible_category
            ON catalog.products (category_id, id)
            WHERE is_visible AND NOT is_archived;

        CREATE INDEX IF NOT EXISTS ix_products_upper_brand
            ON catalog.products (upper(btrim(brand)))
            WHERE brand IS NOT NULL AND NOT is_archived;

        CREATE INDEX IF NOT EXISTS ix_products_archived_created
            ON catalog.products (is_archived, created_at DESC, id);

        CREATE INDEX IF NOT EXISTS ix_products_archived_updated
            ON catalog.products (is_archived, updated_at DESC, id);

        CREATE INDEX IF NOT EXISTS ix_products_sku_compact
            ON catalog.products (regexp_replace(lower(sku), '[^a-zа-яіїєґ0-9]+', '', 'g'))
            WHERE NOT is_archived;

        CREATE INDEX IF NOT EXISTS ix_product_attributes_lower_name_value
            ON catalog.product_attributes (lower(btrim(name)), btrim(value), product_id);

        CREATE INDEX IF NOT EXISTS ix_product_attributes_barcode_norm
            ON catalog.product_attributes (replace(lower(btrim(value)), ' ', ''))
            WHERE lower(btrim(name)) IN (
                'штрихкод', 'штрих-код', 'штрих код', 'barcode', 'ean', 'ean-13', 'ean13', 'ean-8', 'gtin', 'gtin-13', 'gtin13', 'upc',
                'артикул виробника', 'артикул dntrade', 'артикул', 'код виробника', 'код товару', 'manufacturer_sku', 'mpn', 'sku'
            );

        CREATE INDEX IF NOT EXISTS ix_product_stock_store
            ON catalog.product_stock (warehouse_store_id)
            WHERE warehouse_store_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_product_stock_mode
            ON catalog.product_stock (availability_mode)
            WHERE availability_mode <> 'auto';

        CREATE INDEX IF NOT EXISTS ix_product_prices_sale
            ON catalog.product_prices (product_id)
            WHERE amount > 0 AND old_amount IS NOT NULL AND old_amount > amount;

        CREATE INDEX IF NOT EXISTS ix_product_images_credit
            ON catalog.product_images (product_id)
            WHERE credit IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_redirects_created_at_id
            ON catalog.redirects (created_at DESC, id);

        -- Price benchmarks
        CREATE INDEX IF NOT EXISTS ix_product_competitor_links_site_parsed
            ON price_benchmarks.product_competitor_links (site_id, last_parsed_at);

        -- Ordering
        CREATE INDEX IF NOT EXISTS ix_orders_created_at_id
            ON ordering.orders (created_at DESC, id DESC);

        CREATE INDEX IF NOT EXISTS ix_orders_phone_created_at_id
            ON ordering.orders (customer_phone, created_at DESC, id DESC);

        CREATE INDEX IF NOT EXISTS ix_orders_guest_upper_email
            ON ordering.orders (upper(customer_email))
            WHERE customer_id IS NULL AND customer_email IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_orders_lower_number
            ON ordering.orders (lower(number));

        CREATE INDEX IF NOT EXISTS ix_order_items_product_id
            ON ordering.order_items (product_id);

        CREATE INDEX IF NOT EXISTS ix_order_refunds_created_at_id
            ON ordering.order_refunds (created_at DESC, id DESC);

        CREATE INDEX IF NOT EXISTS ix_order_refunds_pending_created
            ON ordering.order_refunds (created_at)
            WHERE status = 'Pending';

        CREATE INDEX IF NOT EXISTS ix_carts_open_updated_at_id
            ON ordering.carts (updated_at DESC, id DESC)
            WHERE jsonb_array_length(items_json) > 0;

        CREATE INDEX IF NOT EXISTS ix_shop_activity_product_occurred
            ON ordering.shop_activity_events (product_id, occurred_at DESC);

        CREATE INDEX IF NOT EXISTS ix_shop_activity_customer_occurred
            ON ordering.shop_activity_events (customer_id, occurred_at DESC)
            WHERE customer_id IS NOT NULL;

        -- Customers & Content
        CREATE INDEX IF NOT EXISTS ix_customers_created_at_id
            ON customers.customers (created_at DESC, id);

        CREATE INDEX IF NOT EXISTS ix_customers_name_trgm
            ON customers.customers USING gin (name gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_customers_email_trgm
            ON customers.customers USING gin (email gin_trgm_ops);

        CREATE INDEX IF NOT EXISTS ix_service_requests_created_at_id
            ON content.service_requests (created_at DESC, id DESC);

        CREATE INDEX IF NOT EXISTS ix_service_requests_add_dirs
            ON content.service_requests USING gin (additional_direction_codes);

        -- Accounting & POS indexes
        CREATE INDEX IF NOT EXISTS ix_references_kind_source_lower_id
            ON accounting.references (kind, source_account, lower(source_id))
            WHERE source_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_documents_source_lower_org_id
            ON accounting.documents (source_account, lower(organization_id))
            WHERE organization_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_documents_store_ids_gin
            ON accounting.documents USING gin (store_ids);

        CREATE INDEX IF NOT EXISTS ix_documents_pos_sales_day
            ON accounting.documents (day DESC, id DESC)
            WHERE source_account = 'polivalko-native'
              AND entity_type = 'invoice'
              AND kind = 'out'
              AND status = 'posted'
              AND details->>'origin' = 'pos';

        CREATE INDEX IF NOT EXISTS ix_documents_pos_org_shift
            ON accounting.documents (native_org_id, lower(details->'pos'->>'shiftId'))
            WHERE source_account = 'polivalko-native'
              AND status = 'posted'
              AND details->>'origin' = 'pos';

        CREATE INDEX IF NOT EXISTS ix_documents_dntrade_receipts_active_day
            ON accounting.documents (day DESC, id DESC)
            WHERE source_account = 'valko-dntrade'
              AND entity_type = 'receipt'
              AND lower(btrim(coalesce(status, ''))) = 'active'
              AND day IS NOT NULL
              AND total > 0;

        CREATE INDEX IF NOT EXISTS ix_documents_dntrade_return_parent
            ON accounting.documents (
                lower(coalesce(
                    nullif(btrim(parent_ref), ''),
                    CASE jsonb_typeof(details->'parent_document')
                        WHEN 'string' THEN nullif(btrim(details->>'parent_document'), '')
                        WHEN 'number' THEN details->>'parent_document'
                        WHEN 'object' THEN nullif(coalesce(
                            nullif(btrim(details->'parent_document'->>'external_id'), ''),
                            btrim(details->'parent_document'->>'id')
                        ), '')
                    END,
                    ''
                ))
            )
            WHERE source_account = 'valko-dntrade'
              AND entity_type = 'customerReturn';

        CREATE INDEX IF NOT EXISTS ix_documents_draft_outgoing_day
            ON accounting.documents (day)
            WHERE entity_type = 'invoice'
              AND lower(btrim(coalesce(status, ''))) IN ('draft', 'чернетка');

        CREATE INDEX IF NOT EXISTS ix_documents_native_transfers
            ON accounting.documents (native_org_id, native_target_store_id, day DESC)
            WHERE source_account = 'polivalko-native'
              AND entity_type = 'stockOperation'
              AND kind = 'transfer'
              AND status = 'posted';

        CREATE INDEX IF NOT EXISTS ix_documents_crossdock_orders
            ON accounting.documents USING gin ((details->'crossdockOrderIds'))
            WHERE source_account = 'polivalko-native'
              AND entity_type = 'invoice'
              AND kind = 'in'
              AND details ? 'crossdockOrderIds';

        CREATE INDEX IF NOT EXISTS ix_money_transactions_day_desc
            ON accounting.money_transactions (day DESC, created_at DESC, id DESC);

        CREATE INDEX IF NOT EXISTS ix_money_transactions_order_id
            ON accounting.money_transactions (order_id, day)
            WHERE order_id IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_partners_phone_digits_trgm
            ON accounting.partners USING gin (phone_digits gin_trgm_ops)
            WHERE phone_digits IS NOT NULL AND merged_into IS NULL;

        CREATE INDEX IF NOT EXISTS ix_payment_bills_status_day_created
            ON accounting.payment_bills (status, day DESC, created_at DESC, id DESC);

        CREATE INDEX IF NOT EXISTS ix_payment_bills_day_created
            ON accounting.payment_bills (day DESC, created_at DESC, id DESC);

        CREATE INDEX IF NOT EXISTS ix_gift_certificates_org_day
            ON accounting.gift_certificates (org_id, issued_day DESC);

        CREATE INDEX IF NOT EXISTS ix_payout_statements_account_day
            ON accounting.payout_statements (account_id, day DESC, reference, id DESC);

        CREATE INDEX IF NOT EXISTS ix_recommendation_offers_offered_at
            ON accounting.recommendation_offers (offered_at DESC);

        CREATE INDEX IF NOT EXISTS ix_recommendation_offers_last_purchase
            ON accounting.recommendation_offers (last_purchase DESC);

        CREATE INDEX IF NOT EXISTS ix_supplier_offers_active_partner
            ON accounting.supplier_offers (partner_id, updated_at, stock_quantity, product_id)
            WHERE NOT is_disabled AND stock_quantity > 0;

        DROP INDEX IF EXISTS accounting.ix_inventory_lines_code_unit;
        CREATE INDEX IF NOT EXISTS ix_inventory_lines_code_unit
            ON accounting.inventory_lines (lower(code), report_id) INCLUDE (unit)
            WHERE nullif(btrim(unit), '') IS NOT NULL;

        -- =====================================================================
        -- 2. Trigger-maintained DNTrade money & settlement projections
        -- =====================================================================
        CREATE OR REPLACE FUNCTION accounting.map_dntrade_expense_category(
            p_entity_type text,
            p_kind text,
            p_cost_title text
        ) RETURNS text LANGUAGE sql IMMUTABLE AS $$
            SELECT CASE
                WHEN p_entity_type = 'bankPayment' AND lower(coalesce(p_kind, '')) = 'salary' THEN 'Зарплата персоналу'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%зарплат%'
                  OR lower(coalesce(p_cost_title, '')) LIKE '%заплат%' THEN 'Зарплата персоналу'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%комунал%' THEN 'Комунальні платежі та інтернет'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%оренд%' THEN 'Оренда приміщення'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%податк%'
                 AND lower(coalesce(p_cost_title, '')) LIKE '%найм%' THEN 'Податки за найманих'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%податк%' THEN 'Податки ФОП'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%доставк%' THEN 'Доставки'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%магазин%' THEN 'Поточні витрати на магазин'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%програмн%' THEN 'Програмне забезпечення (Навколо, Checkbox)'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%звязк%'
                  OR lower(coalesce(p_cost_title, '')) LIKE '%зв''язк%'
                  OR lower(coalesce(p_cost_title, '')) LIKE '%зв’язк%' THEN 'Послуги зв’язку'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%коміс%' THEN 'Комісія банку'
                WHEN lower(coalesce(p_cost_title, '')) LIKE '%власн%' THEN '__owner_draw__'
                ELSE nullif(btrim(p_cost_title), '')
            END;
        $$;

        CREATE OR REPLACE FUNCTION accounting.parse_dntrade_timestamp(
            p_raw_date text,
            p_day date
        ) RETURNS timestamptz LANGUAGE plpgsql STABLE AS $$
        BEGIN
            IF p_raw_date IS NOT NULL THEN
                IF p_raw_date ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T' THEN
                    RETURN p_raw_date::timestamptz;
                ELSIF p_raw_date ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}' THEN
                    RETURN p_raw_date::timestamp AT TIME ZONE 'Europe/Kyiv';
                END IF;
            END IF;
            RETURN p_day::timestamp AT TIME ZONE 'Europe/Kyiv';
        EXCEPTION WHEN others THEN
            RETURN p_day::timestamp AT TIME ZONE 'Europe/Kyiv';
        END $$;

        CREATE TABLE IF NOT EXISTS accounting.dntrade_money_entries (
            entry_id uuid PRIMARY KEY,
            document_id uuid NOT NULL REFERENCES accounting.documents(id) ON DELETE CASCADE,
            org_src text NULL,
            organization text NULL,
            account_kind text NOT NULL CHECK (account_kind IN ('cash', 'bank')),
            day date NOT NULL,
            tx_kind text NOT NULL,
            amount numeric(22,2) NOT NULL,
            category text NOT NULL,
            reference text NOT NULL,
            note text NULL,
            created_by text NOT NULL,
            created_at timestamptz NOT NULL,
            currency text NOT NULL,
            in_money_accounts boolean NOT NULL DEFAULT false,
            in_expenses boolean NOT NULL DEFAULT false,
            expense_amount numeric(22,2) NULL,
            expense_reference text NULL,
            expense_category text NULL,
            expense_category_lower text NULL,
            tax_base_rule text NULL,
            tax_tx_kind text NULL,
            tax_amount numeric(22,2) NULL,
            tax_reference text NULL
        );

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_document
            ON accounting.dntrade_money_entries (document_id);

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_account_day
            ON accounting.dntrade_money_entries (org_src, account_kind, day DESC, created_at DESC, entry_id DESC)
            WHERE in_money_accounts;

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_day_created
            ON accounting.dntrade_money_entries (day DESC, created_at DESC, entry_id DESC)
            WHERE in_money_accounts;

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_expenses_day
            ON accounting.dntrade_money_entries (day DESC, document_id DESC)
            WHERE in_expenses;

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_expense_cat
            ON accounting.dntrade_money_entries (expense_category_lower)
            WHERE in_expenses AND expense_category_lower IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_dntrade_money_entries_tax_org_day
            ON accounting.dntrade_money_entries (org_src, day DESC, entry_id DESC)
            WHERE tax_base_rule IS NOT NULL;

        CREATE TABLE IF NOT EXISTS accounting.dntrade_settlement_docs (
            document_id uuid PRIMARY KEY REFERENCES accounting.documents(id) ON DELETE CASCADE,
            org_src text NOT NULL,
            native_partner_id uuid NULL,
            partner_ref_lower text NULL,
            currency text NOT NULL,
            is_uah boolean NOT NULL,
            day date NOT NULL,
            debit numeric(22,2) NOT NULL,
            credit numeric(22,2) NOT NULL,
            queue_kind text NULL CHECK (queue_kind IS NULL OR queue_kind IN ('receivable', 'payable')),
            due numeric(22,2) NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_dntrade_settlement_docs_org_day
            ON accounting.dntrade_settlement_docs (org_src, day);

        CREATE INDEX IF NOT EXISTS ix_dntrade_settlement_docs_partner_ref
            ON accounting.dntrade_settlement_docs (partner_ref_lower)
            WHERE native_partner_id IS NULL AND partner_ref_lower IS NOT NULL;

        CREATE INDEX IF NOT EXISTS ix_dntrade_settlement_docs_native_partner
            ON accounting.dntrade_settlement_docs (native_partner_id)
            WHERE native_partner_id IS NOT NULL;

        CREATE OR REPLACE FUNCTION accounting.sync_dntrade_document_projections()
        RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            v_org_src text;
            v_status_norm text;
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

            v_org_src := lower(coalesce(nullif(NEW.organization_id, ''), NEW.details->'organization'->>'external_id'));
            v_kind_lower := lower(coalesce(NEW.kind, ''));
            v_status_norm := lower(btrim(coalesce(NEW.status, '')));

            -- 1. Project accounting.dntrade_money_entries (MoneyAccounts + ExpenseConstructor + TaxIncomeRegister)
            IF v_status_norm = 'active'
               AND NEW.entity_type IN ('receipt', 'customerReturn', 'cashOrder', 'bankPayment') THEN

                v_pay_type := lower(coalesce(NEW.details->>'payment_type', ''));
                v_currency := CASE lower(btrim(coalesce(nullif(NEW.currency, ''), nullif(NEW.details->>'currency_iso', ''), 'uah')))
                    WHEN '' THEN 'UAH'
                    WHEN '980' THEN 'UAH'
                    WHEN 'uah' THEN 'UAH'
                    WHEN '840' THEN 'USD'
                    WHEN '978' THEN 'EUR'
                    ELSE upper(btrim(coalesce(nullif(NEW.currency, ''), NEW.details->>'currency_iso')))
                END;
                v_num_display := coalesce(NEW.number, NEW.source_id);
                v_num_tax := coalesce(nullif(btrim(NEW.number), ''), NEW.source_id);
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
                v_created_at := accounting.parse_dntrade_timestamp(NEW.details->>'date', NEW.day);

                IF NEW.entity_type = 'receipt' THEN
                    IF v_pay_type = 'mixed' THEN
                        v_cashless := round(coalesce(accounting.stock_number(NEW.details->>'cashless'), 0), 2);
                        v_cash_amt := round(NEW.total - v_cashless, 2);
                        v_bank_amt := v_cashless;
                        IF v_cash_amt <> 0 THEN
                            INSERT INTO accounting.dntrade_money_entries (
                                entry_id, document_id, org_src, organization, account_kind, day, tx_kind, amount,
                                category, reference, note, created_by, created_at, currency,
                                in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                            ) VALUES (
                                NEW.id, NEW.id, v_org_src, NEW.organization, 'cash', NEW.day, 'order_payment', v_cash_amt,
                                'Продаж готівкою (DNTrade)', 'Чек №' || v_num_display, v_note, v_created_by, v_created_at, v_currency,
                                (NEW.status = 'active'), false,
                                CASE WHEN NEW.total > 0 AND round(abs(NEW.total) - coalesce(accounting.stock_number(NEW.details->>'cashless'), 0), 2) <> 0 THEN 'receipt' END,
                                'order_payment',
                                CASE WHEN NEW.total > 0 THEN round(abs(NEW.total) - coalesce(accounting.stock_number(NEW.details->>'cashless'), 0), 2)::numeric(22,2) END,
                                'Чек №' || v_num_tax || ' (DNTrade)'
                            );
                        END IF;
                        IF v_bank_amt <> 0 THEN
                            INSERT INTO accounting.dntrade_money_entries (
                                entry_id, document_id, org_src, organization, account_kind, day, tx_kind, amount,
                                category, reference, note, created_by, created_at, currency,
                                in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                            ) VALUES (
                                md5(NEW.id::text || ':bank')::uuid, NEW.id, v_org_src, NEW.organization, 'bank', NEW.day, 'order_payment', v_bank_amt,
                                'Продаж карткою (DNTrade)', 'Чек №' || v_num_display, v_note, v_created_by, v_created_at, v_currency,
                                (NEW.status = 'active'), false,
                                CASE WHEN NEW.total > 0 THEN 'receipt' END,
                                'order_payment',
                                CASE WHEN NEW.total > 0 THEN v_bank_amt END,
                                'Чек №' || v_num_tax || ' (DNTrade)'
                            );
                        END IF;
                    ELSE
                        INSERT INTO accounting.dntrade_money_entries (
                            entry_id, document_id, org_src, organization, account_kind, day, tx_kind, amount,
                            category, reference, note, created_by, created_at, currency,
                            in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                        ) VALUES (
                            NEW.id, NEW.id, v_org_src, NEW.organization,
                            CASE WHEN v_pay_type = 'cashless' THEN 'bank' ELSE 'cash' END,
                            NEW.day, 'order_payment', round(NEW.total, 2),
                            CASE WHEN v_pay_type = 'cashless' THEN 'Продаж карткою (DNTrade)' ELSE 'Продаж готівкою (DNTrade)' END,
                            'Чек №' || v_num_display, v_note, v_created_by, v_created_at, v_currency,
                            (NEW.status = 'active'), false,
                            CASE WHEN NEW.total > 0 THEN 'receipt' END,
                            'order_payment',
                            CASE WHEN NEW.total > 0 THEN round(abs(NEW.total), 2)::numeric(22,2) END,
                            'Чек №' || v_num_tax || ' (DNTrade)'
                        );
                    END IF;

                ELSIF NEW.entity_type = 'customerReturn' THEN
                    INSERT INTO accounting.dntrade_money_entries (
                        entry_id, document_id, org_src, organization, account_kind, day, tx_kind, amount,
                        category, reference, note, created_by, created_at, currency,
                        in_money_accounts, in_expenses, tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                    ) VALUES (
                        NEW.id, NEW.id, v_org_src, NEW.organization,
                        CASE WHEN v_pay_type = 'cashless' THEN 'bank' ELSE 'cash' END,
                        NEW.day, 'order_refund', round(-NEW.total, 2),
                        'Повернення покупцю (DNTrade)', 'Повернення №' || v_num_display, v_note, v_created_by, v_created_at, v_currency,
                        (NEW.status = 'active'), false,
                        CASE WHEN NEW.total > 0 THEN 'refund' END,
                        'order_refund',
                        CASE WHEN NEW.total > 0 THEN round(-abs(NEW.total), 2)::numeric(22,2) END,
                        'Повернення №' || v_num_tax || ' (DNTrade)'
                    );

                ELSIF NEW.entity_type = 'cashOrder' THEN
                    v_cost_title := nullif(btrim(NEW.details->'cost'->>'title'), '');
                    v_in_money := (NEW.status = 'active') AND v_kind_lower IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance');
                    v_in_expense := (NEW.status = 'active') AND NEW.total > 0 AND v_kind_lower IN ('other_cost', 'costs_out');
                    v_tax_rule := CASE
                        WHEN NEW.total > 0 AND v_kind_lower = 'in' AND (
                            nullif(btrim(coalesce(NEW.parent_ref, '')), '') IS NOT NULL
                            OR (
                                nullif(btrim(coalesce(NEW.partner_ref, '')), '') IS NOT NULL
                                AND lower(btrim(coalesce(NEW.partner_title, ''))) NOT IN ('', 'клієнти', 'кінцевий споживач', 'основний роздрібний покупець', 'основеий роздрібний покупець')
                            )
                        ) THEN 'review'
                    END;
                    IF v_in_money OR v_in_expense OR v_tax_rule IS NOT NULL THEN
                        v_exp_cat := CASE WHEN v_in_expense THEN accounting.map_dntrade_expense_category(NEW.entity_type, NEW.kind, v_cost_title) END;
                        v_exp_ref := CASE WHEN v_in_expense THEN
                            CASE WHEN v_cost_title IS NOT NULL THEN v_cost_title || ' · №' || v_num_display
                                 ELSE 'Витрата DNTrade №' || v_num_display
                            END
                        END;
                        INSERT INTO accounting.dntrade_money_entries (
                            entry_id, document_id, org_src, organization, account_kind, day, tx_kind, amount,
                            category, reference, note, created_by, created_at, currency,
                            in_money_accounts, in_expenses, expense_amount, expense_reference, expense_category, expense_category_lower,
                            tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                        ) VALUES (
                            NEW.id, NEW.id, v_org_src, NEW.organization, 'cash', NEW.day,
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
                            v_note, v_created_by, v_created_at, v_currency,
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
                            END
                        );
                    END IF;

                ELSIF NEW.entity_type = 'bankPayment' THEN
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
                            entry_id, document_id, org_src, organization, account_kind, day, tx_kind, amount,
                            category, reference, note, created_by, created_at, currency,
                            in_money_accounts, in_expenses, expense_amount, expense_reference, expense_category, expense_category_lower,
                            tax_base_rule, tax_tx_kind, tax_amount, tax_reference
                        ) VALUES (
                            NEW.id, NEW.id, v_org_src, NEW.organization, 'bank', NEW.day,
                            CASE WHEN v_kind_lower = 'in' THEN 'income' ELSE 'expense' END,
                            CASE WHEN v_kind_lower = 'in' THEN round(NEW.total, 2) ELSE round(-NEW.total, 2) END,
                            CASE
                                WHEN v_kind_lower = 'in' THEN 'Надходження на рахунок (DNTrade)'
                                WHEN v_kind_lower = 'salary' THEN 'Зарплата (DNTrade)'
                                ELSE 'Списання з рахунку (DNTrade)'
                            END,
                            'Банк №' || v_num_display, v_note, v_created_by, v_created_at, v_currency,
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
               AND btrim(v_org_src) <> ''
               AND (NEW.native_partner_id IS NOT NULL OR v_partner_ref_lower IS NOT NULL)
               AND v_status_settlement IN ('active', 'posted', 'активний', 'активна')
               AND (
                   (NEW.entity_type = 'invoice' AND v_kind_lower IN ('in', 'comming', 'out', 'back_from_provider'))
                   OR NEW.entity_type IN ('supplierReturn', 'customerReturn')
                   OR (NEW.entity_type IN ('bankPayment', 'cashOrder') AND v_kind_lower IN ('in', 'out'))
               ) THEN

                v_is_uah := lower(btrim(coalesce(NEW.currency, ''))) IN ('', '980', 'uah');
                v_currency := CASE lower(btrim(coalesce(NEW.currency, '')))
                    WHEN '' THEN 'UAH'
                    WHEN '980' THEN 'UAH'
                    WHEN 'uah' THEN 'UAH'
                    WHEN '840' THEN 'USD'
                    WHEN '978' THEN 'EUR'
                    ELSE upper(btrim(NEW.currency))
                END;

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

        LOCK TABLE accounting.documents IN SHARE ROW EXCLUSIVE MODE;

        DROP TRIGGER IF EXISTS maintain_dntrade_projections ON accounting.documents;
        CREATE TRIGGER maintain_dntrade_projections
            AFTER INSERT OR UPDATE OF source_account, source_id, entity_type, kind, status, currency, day, total, number,
                organization_id, organization, native_partner_id, partner_ref, partner_title, parent_ref, details
            ON accounting.documents
            FOR EACH ROW
            EXECUTE FUNCTION accounting.sync_dntrade_document_projections();

        -- Backfill accounting.dntrade_money_entries
        WITH base AS (
            SELECT
                d.id,
                d.source_id,
                d.entity_type,
                d.kind,
                lower(coalesce(d.kind, '')) AS kind_lower,
                d.status,
                d.day,
                d.total,
                d.organization,
                lower(coalesce(nullif(d.organization_id, ''), d.details->'organization'->>'external_id')) AS org_src,
                lower(coalesce(d.details->>'payment_type', '')) AS pay_type,
                CASE lower(btrim(coalesce(nullif(d.currency, ''), nullif(d.details->>'currency_iso', ''), 'uah')))
                    WHEN '' THEN 'UAH'
                    WHEN '980' THEN 'UAH'
                    WHEN 'uah' THEN 'UAH'
                    WHEN '840' THEN 'USD'
                    WHEN '978' THEN 'EUR'
                    ELSE upper(btrim(coalesce(nullif(d.currency, ''), d.details->>'currency_iso')))
                END AS currency,
                coalesce(d.number, d.source_id) AS num_display,
                coalesce(nullif(btrim(d.number), ''), d.source_id) AS num_tax,
                nullif(btrim(coalesce(d.partner_title, '')), '') AS partner_title_clean,
                nullif(btrim(coalesce(d.partner_ref, '')), '') AS partner_ref_clean,
                nullif(btrim(coalesce(d.parent_ref, '')), '') AS parent_ref_clean,
                nullif(btrim(d.details->'cost'->>'title'), '') AS cost_title,
                nullif(btrim(concat_ws(' · ',
                    CASE WHEN lower(btrim(coalesce(d.partner_title, ''))) IN ('клієнти', 'основеий роздрібний покупець', 'основний роздрібний покупець')
                         THEN NULL
                         ELSE nullif(btrim(d.partner_title), '')
                    END,
                    nullif(btrim(d.details->>'note'), '')
                )), '') AS note,
                CASE WHEN nullif(btrim(d.details->'user'->>'name'), '') IS NOT NULL
                     THEN btrim(d.details->'user'->>'name') || ' · DNTrade'
                     ELSE 'DNTrade'
                END AS created_by,
                accounting.parse_dntrade_timestamp(d.details->>'date', d.day) AS created_at,
                coalesce(accounting.stock_number(d.details->>'cashless'), 0) AS cashless_num
            FROM accounting.documents d
            WHERE d.source_account = 'valko-dntrade'
              AND lower(btrim(coalesce(d.status, ''))) = 'active'
              AND d.day IS NOT NULL
              AND d.total IS NOT NULL
              AND d.total <> 0
              AND d.entity_type IN ('receipt', 'customerReturn', 'cashOrder', 'bankPayment')
        ),
        expanded AS (
            -- receipt cash / non-mixed
            SELECT
                b.id AS entry_id, b.id AS document_id, b.org_src, b.organization,
                CASE WHEN b.pay_type = 'cashless' THEN 'bank' ELSE 'cash' END AS account_kind,
                b.day, 'order_payment'::text AS tx_kind,
                CASE WHEN b.pay_type = 'mixed' THEN round(b.total - b.cashless_num, 2) ELSE round(b.total, 2) END AS amount,
                CASE WHEN b.pay_type = 'cashless' THEN 'Продаж карткою (DNTrade)' ELSE 'Продаж готівкою (DNTrade)' END AS category,
                'Чек №' || b.num_display AS reference,
                b.note, b.created_by, b.created_at, b.currency,
                (b.status = 'active') AS in_money_accounts,
                false AS in_expenses,
                NULL::numeric(22,2) AS expense_amount,
                NULL::text AS expense_reference,
                NULL::text AS expense_category,
                CASE WHEN b.total > 0 THEN 'receipt' END AS tax_base_rule,
                'order_payment'::text AS tax_tx_kind,
                CASE WHEN b.total > 0 THEN
                    (CASE WHEN b.pay_type = 'mixed' THEN round(abs(b.total) - b.cashless_num, 2) ELSE round(abs(b.total), 2) END)::numeric(22,2)
                END AS tax_amount,
                'Чек №' || b.num_tax || ' (DNTrade)' AS tax_reference
            FROM base b
            WHERE b.entity_type = 'receipt'
              AND (b.pay_type <> 'mixed' OR round(b.total - b.cashless_num, 2) <> 0)

            UNION ALL

            -- receipt mixed bank leg
            SELECT
                md5(b.id::text || ':bank')::uuid AS entry_id, b.id AS document_id, b.org_src, b.organization,
                'bank'::text AS account_kind,
                b.day, 'order_payment'::text AS tx_kind,
                round(b.cashless_num, 2) AS amount,
                'Продаж карткою (DNTrade)'::text AS category,
                'Чек №' || b.num_display AS reference,
                b.note, b.created_by, b.created_at, b.currency,
                (b.status = 'active') AS in_money_accounts,
                false AS in_expenses,
                NULL::numeric(22,2), NULL::text, NULL::text,
                CASE WHEN b.total > 0 THEN 'receipt' END AS tax_base_rule,
                'order_payment'::text AS tax_tx_kind,
                CASE WHEN b.total > 0 THEN round(b.cashless_num, 2)::numeric(22,2) END AS tax_amount,
                'Чек №' || b.num_tax || ' (DNTrade)' AS tax_reference
            FROM base b
            WHERE b.entity_type = 'receipt'
              AND b.pay_type = 'mixed'
              AND round(b.cashless_num, 2) <> 0

            UNION ALL

            -- customerReturn
            SELECT
                b.id, b.id, b.org_src, b.organization,
                CASE WHEN b.pay_type = 'cashless' THEN 'bank' ELSE 'cash' END,
                b.day, 'order_refund'::text, round(-b.total, 2),
                'Повернення покупцю (DNTrade)'::text,
                'Повернення №' || b.num_display,
                b.note, b.created_by, b.created_at, b.currency,
                (b.status = 'active'), false,
                NULL::numeric(22,2), NULL::text, NULL::text,
                CASE WHEN b.total > 0 THEN 'refund' END,
                'order_refund'::text,
                CASE WHEN b.total > 0 THEN round(-abs(b.total), 2)::numeric(22,2) END,
                'Повернення №' || b.num_tax || ' (DNTrade)'
            FROM base b
            WHERE b.entity_type = 'customerReturn'

            UNION ALL

            -- cashOrder
            SELECT
                b.id, b.id, b.org_src, b.organization, 'cash'::text,
                b.day,
                CASE WHEN b.kind_lower IN ('in', 'in_start') THEN 'income' ELSE 'expense' END,
                CASE WHEN b.kind_lower IN ('in', 'in_start') THEN round(b.total, 2) ELSE round(-b.total, 2) END,
                CASE
                    WHEN b.kind_lower IN ('in', 'in_start') THEN 'Внесення в касу (DNTrade)'
                    WHEN b.kind_lower = 'correct' THEN 'Інкасація / вилучення (DNTrade)'
                    ELSE coalesce(b.cost_title, 'Видача з каси (DNTrade)')
                END,
                CASE
                    WHEN b.kind_lower IN ('in', 'in_start') THEN 'ПКО №' || b.num_display
                    WHEN b.kind_lower = 'correct' THEN 'Вилучення №' || b.num_display
                    ELSE 'ВКО №' || b.num_display
                END,
                b.note, b.created_by, b.created_at, b.currency,
                ((b.status = 'active') AND b.kind_lower IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance')),
                ((b.status = 'active') AND b.total > 0 AND b.kind_lower IN ('other_cost', 'costs_out')),
                CASE WHEN (b.status = 'active') AND b.total > 0 AND b.kind_lower IN ('other_cost', 'costs_out') THEN round(abs(b.total), 2) END,
                CASE WHEN (b.status = 'active') AND b.total > 0 AND b.kind_lower IN ('other_cost', 'costs_out') THEN
                    CASE WHEN b.cost_title IS NOT NULL THEN b.cost_title || ' · №' || b.num_display ELSE 'Витрата DNTrade №' || b.num_display END
                END,
                CASE WHEN (b.status = 'active') AND b.total > 0 AND b.kind_lower IN ('other_cost', 'costs_out') THEN
                    accounting.map_dntrade_expense_category(b.entity_type, b.kind, b.cost_title)
                END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' AND (
                    b.parent_ref_clean IS NOT NULL
                    OR (b.partner_ref_clean IS NOT NULL AND lower(coalesce(b.partner_title_clean, '')) NOT IN ('', 'клієнти', 'кінцевий споживач', 'основний роздрібний покупець', 'основеий роздрібний покупець'))
                ) THEN 'review' END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' AND (
                    b.parent_ref_clean IS NOT NULL
                    OR (b.partner_ref_clean IS NOT NULL AND lower(coalesce(b.partner_title_clean, '')) NOT IN ('', 'клієнти', 'кінцевий споживач', 'основний роздрібний покупець', 'основеий роздрібний покупець'))
                ) THEN 'invoice_payment' END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' AND (
                    b.parent_ref_clean IS NOT NULL
                    OR (b.partner_ref_clean IS NOT NULL AND lower(coalesce(b.partner_title_clean, '')) NOT IN ('', 'клієнти', 'кінцевий споживач', 'основний роздрібний покупець', 'основеий роздрібний покупець'))
                ) THEN round(abs(b.total), 2)::numeric(22,2) END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' AND (
                    b.parent_ref_clean IS NOT NULL
                    OR (b.partner_ref_clean IS NOT NULL AND lower(coalesce(b.partner_title_clean, '')) NOT IN ('', 'клієнти', 'кінцевий споживач', 'основний роздрібний покупець', 'основеий роздрібний покупець'))
                ) THEN 'ПКО №' || b.num_tax || CASE WHEN b.partner_title_clean IS NOT NULL THEN ' · ' || b.partner_title_clean ELSE '' END || ' (DNTrade)' END
            FROM base b
            WHERE b.entity_type = 'cashOrder'
              AND (
                  b.kind_lower IN ('in', 'in_start', 'correct', 'out', 'costs_out', 'advance', 'other_cost')
              )

            UNION ALL

            -- bankPayment
            SELECT
                b.id, b.id, b.org_src, b.organization, 'bank'::text,
                b.day,
                CASE WHEN b.kind_lower = 'in' THEN 'income' ELSE 'expense' END,
                CASE WHEN b.kind_lower = 'in' THEN round(b.total, 2) ELSE round(-b.total, 2) END,
                CASE
                    WHEN b.kind_lower = 'in' THEN 'Надходження на рахунок (DNTrade)'
                    WHEN b.kind_lower = 'salary' THEN 'Зарплата (DNTrade)'
                    ELSE 'Списання з рахунку (DNTrade)'
                END,
                'Банк №' || b.num_display,
                b.note, b.created_by, b.created_at, b.currency,
                ((b.status = 'active') AND b.kind_lower IN ('in', 'out', 'salary', 'costs_out')),
                ((b.status = 'active') AND b.total > 0 AND (b.kind_lower IN ('salary', 'costs_out', 'other_cost') OR (b.kind_lower = 'out' AND b.cost_title IS NOT NULL))),
                CASE WHEN (b.status = 'active') AND b.total > 0 AND (b.kind_lower IN ('salary', 'costs_out', 'other_cost') OR (b.kind_lower = 'out' AND b.cost_title IS NOT NULL)) THEN round(abs(b.total), 2) END,
                CASE WHEN (b.status = 'active') AND b.total > 0 AND (b.kind_lower IN ('salary', 'costs_out', 'other_cost') OR (b.kind_lower = 'out' AND b.cost_title IS NOT NULL)) THEN
                    CASE
                        WHEN b.kind_lower = 'salary' THEN 'Зарплата (банк №' || b.num_display || ')'
                        WHEN b.cost_title IS NOT NULL THEN b.cost_title || ' · №' || b.num_display
                        ELSE 'Витрата DNTrade №' || b.num_display
                    END
                END,
                CASE WHEN (b.status = 'active') AND b.total > 0 AND (b.kind_lower IN ('salary', 'costs_out', 'other_cost') OR (b.kind_lower = 'out' AND b.cost_title IS NOT NULL)) THEN
                    accounting.map_dntrade_expense_category(b.entity_type, b.kind, b.cost_title)
                END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' THEN
                    CASE WHEN b.partner_ref_clean IS NOT NULL OR b.partner_title_clean IS NOT NULL OR b.parent_ref_clean IS NOT NULL THEN 'receipt' ELSE 'review' END
                END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' THEN
                    CASE WHEN b.partner_ref_clean IS NOT NULL OR b.partner_title_clean IS NOT NULL THEN 'invoice_payment' ELSE 'income' END
                END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' THEN round(abs(b.total), 2)::numeric(22,2) END,
                CASE WHEN b.total > 0 AND b.kind_lower = 'in' THEN
                    'Банк №' || b.num_tax || CASE WHEN b.partner_title_clean IS NOT NULL THEN ' · ' || b.partner_title_clean ELSE '' END || ' (DNTrade)'
                END
            FROM base b
            WHERE b.entity_type = 'bankPayment'
              AND (b.kind_lower IN ('in', 'out', 'salary', 'costs_out', 'other_cost'))
        )
        INSERT INTO accounting.dntrade_money_entries (
            entry_id, document_id, org_src, organization, account_kind, day, tx_kind, amount,
            category, reference, note, created_by, created_at, currency,
            in_money_accounts, in_expenses, expense_amount, expense_reference, expense_category, expense_category_lower,
            tax_base_rule, tax_tx_kind, tax_amount, tax_reference
        )
        SELECT
            e.entry_id, e.document_id, e.org_src, e.organization, e.account_kind, e.day, e.tx_kind, e.amount,
            e.category, e.reference, e.note, e.created_by, e.created_at, e.currency,
            e.in_money_accounts, e.in_expenses, e.expense_amount, e.expense_reference, e.expense_category, lower(e.expense_category),
            e.tax_base_rule, e.tax_tx_kind, e.tax_amount, e.tax_reference
        FROM expanded e
        WHERE e.in_money_accounts OR e.in_expenses OR e.tax_base_rule IS NOT NULL
        ON CONFLICT (entry_id) DO NOTHING;

        -- Backfill accounting.dntrade_settlement_docs
        INSERT INTO accounting.dntrade_settlement_docs (
            document_id, org_src, native_partner_id, partner_ref_lower, currency, is_uah, day, debit, credit, queue_kind, due
        )
        SELECT
            doc.id,
            lower(coalesce(nullif(doc.organization_id, ''), doc.details->'organization'->>'external_id')) AS org_src,
            doc.native_partner_id,
            lower(nullif(btrim(doc.partner_ref), '')) AS partner_ref_lower,
            CASE lower(btrim(coalesce(doc.currency, '')))
                WHEN '' THEN 'UAH'
                WHEN '980' THEN 'UAH'
                WHEN 'uah' THEN 'UAH'
                WHEN '840' THEN 'USD'
                WHEN '978' THEN 'EUR'
                ELSE upper(btrim(doc.currency))
            END AS currency,
            lower(btrim(coalesce(doc.currency, ''))) IN ('', '980', 'uah') AS is_uah,
            doc.day,
            CASE
                WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider'))
                     OR doc.entity_type = 'supplierReturn'
                     OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'out')
                THEN round(abs(doc.total), 2)
                ELSE 0::numeric(22,2)
            END AS debit,
            CASE
                WHEN (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming'))
                     OR doc.entity_type = 'customerReturn'
                     OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) = 'in')
                THEN round(abs(doc.total), 2)
                ELSE 0::numeric(22,2)
            END AS credit,
            CASE
                WHEN doc.total > 0 AND ((doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('out', 'back_from_provider')) OR doc.entity_type = 'supplierReturn')
                    THEN 'receivable'
                WHEN doc.total > 0 AND ((doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming')) OR doc.entity_type = 'customerReturn')
                    THEN 'payable'
                ELSE NULL
            END AS queue_kind,
            round(abs(doc.total), 2) AS due
        FROM accounting.documents doc
        WHERE doc.source_account = 'valko-dntrade'
          AND doc.day IS NOT NULL
          AND doc.total IS NOT NULL
          AND doc.total <> 0
          AND (doc.native_partner_id IS NOT NULL OR nullif(btrim(doc.partner_ref), '') IS NOT NULL)
          AND nullif(btrim(coalesce(nullif(doc.organization_id, ''), doc.details->'organization'->>'external_id')), '') IS NOT NULL
          AND lower(btrim(coalesce(nullif(btrim(doc.status), ''), doc.details->>'status', ''))) IN ('active', 'posted', 'активний', 'активна')
          AND (
              (doc.entity_type = 'invoice' AND lower(coalesce(doc.kind, '')) IN ('in', 'comming', 'out', 'back_from_provider'))
              OR doc.entity_type IN ('supplierReturn', 'customerReturn')
              OR (doc.entity_type IN ('bankPayment', 'cashOrder') AND lower(coalesce(doc.kind, '')) IN ('in', 'out'))
          )
        ON CONFLICT (document_id) DO NOTHING;

        -- =====================================================================
        -- 3. Optimize views: invoice_operations, tax_income_register,
        --    dntrade_partner_balances, dntrade_queue_documents
        -- =====================================================================
        CREATE OR REPLACE VIEW accounting.invoice_operations AS
        SELECT d.id, d.status, d.kind, d.day, d.total, d.currency, d.native_partner_id AS partner_id,
            d.native_org_id AS org_id, d.native_store_id AS store_id,
            coalesce(p.paid, 0) + coalesce(s.amount, 0) + coalesce(g.amount, 0) AS paid,
            CASE WHEN d.status = 'posted' THEN d.total - coalesce(p.paid, 0) - coalesce(s.amount, 0) - coalesce(g.amount, 0) END AS due
        FROM accounting.documents d
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE document_id = d.id
        ) p ON d.status <> 'draft'
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS amount FROM accounting.settlement_offsets WHERE receivable_document_id = d.id OR payable_document_id = d.id
        ) s ON d.status <> 'draft'
        LEFT JOIN LATERAL (
            SELECT sum(amount) AS amount FROM accounting.gift_certificate_redemptions WHERE sale_document_id = d.id
        ) g ON d.status <> 'draft'
        WHERE d.native_partner_id IS NOT NULL AND
          ((d.entity_type = 'invoice' AND d.kind IN ('in', 'out')) OR (d.entity_type IN ('customerReturn', 'supplierReturn') AND d.kind = d.entity_type));

        CREATE OR REPLACE VIEW accounting.tax_income_register AS
        WITH sources AS (
          SELECT t.id, a.org_id, t.account_id, t.day, t.kind, t.amount, a.currency, a.title AS account, t.reference, t.order_id,
                 o.number AS order_number, d.id AS document_id, d.kind AS document_kind, d.entity_type,
                 coalesce(t.order_payment_id, t.order_refund_id, t.invoice_payment_id, t.transfer_pair_id, t.id) AS source_id,
                 t.transfer_pair_id, t.order_refund_id,
                 (a.currency = 'UAH' AND p.country = 'UA' AND p.legal_form = 'ФОП' AND (
                    (p.tax_regime = 'Єдиний податок, група 2' AND p.vat_status IN ('unknown', 'unregistered')) OR
                    (p.tax_regime = 'Єдиний податок, група 3' AND p.vat_status = 'unregistered')
                 )) IS TRUE AS supported,
                 (m.id IS NOT NULL AND m.amount = t.amount AND m.day = t.day) AS sale_receipt,
                 (r.status = 'Succeeded' AND r.method = 'Manual' AND r.amount = -t.amount AND trim(r.reason) <> '') IS TRUE AS sale_refund
          FROM accounting.money_transactions t
          JOIN accounting.money_accounts a ON a.id = t.account_id
          LEFT JOIN ordering.orders o ON o.id = t.order_id
          LEFT JOIN ordering.order_manual_payments m ON m.id = t.order_payment_id AND m.order_id = t.order_id AND m.account_id = t.account_id
          LEFT JOIN ordering.order_refunds r ON r.id = t.order_refund_id AND r.order_id = t.order_id
          LEFT JOIN accounting.invoice_payments ip ON ip.id = t.invoice_payment_id AND ip.account_id = t.account_id
          LEFT JOIN accounting.documents d ON d.id = ip.document_id AND d.native_org_id = a.org_id
          LEFT JOIN LATERAL (
              SELECT country, legal_form, tax_regime, vat_status
              FROM accounting.organization_tax_profiles
              WHERE org_id = a.org_id AND effective_from <= t.day
              ORDER BY effective_from DESC
              LIMIT 1
          ) p ON true
        ), classified AS (
          SELECT s.*, CASE
            WHEN s.kind IN ('transfer_in', 'transfer_out') THEN
              CASE WHEN EXISTS (
                SELECT 1 FROM accounting.money_transactions other
                JOIN accounting.money_accounts oa ON oa.id = other.account_id
                WHERE other.transfer_pair_id = s.transfer_pair_id
                  AND other.account_id <> s.account_id
                  AND oa.org_id = s.org_id
                  AND oa.currency = s.currency
                  AND other.amount = -s.amount
                  AND other.day = s.day
                  AND other.kind = CASE s.kind WHEN 'transfer_in' THEN 'transfer_out' ELSE 'transfer_in' END
              ) THEN 'transfer' ELSE 'unmatched_transfer' END
            WHEN NOT s.supported THEN 'profile'
            WHEN s.kind = 'order_payment' AND s.sale_receipt AND s.amount > 0 THEN 'receipt'
            WHEN s.kind = 'order_refund' AND s.sale_refund AND s.amount < 0 AND coalesce(ob.order_balance, -1) >= 0 THEN 'refund'
            WHEN s.kind = 'invoice_payment' AND s.entity_type = 'invoice' AND s.document_kind = 'out' AND s.amount > 0 THEN 'receipt'
            WHEN s.kind = 'invoice_payment' AND s.entity_type = 'invoice' AND s.document_kind = 'in' AND s.amount < 0 THEN 'excluded'
            ELSE 'review' END AS rule
          FROM sources s
          LEFT JOIN LATERAL (
            SELECT sum(
              CASE
                WHEN t2.kind = 'order_payment'
                  AND (m2.id IS NOT NULL AND m2.amount = t2.amount AND m2.day = t2.day)
                  AND ((a2.currency = 'UAH' AND p2.country = 'UA' AND p2.legal_form = 'ФОП' AND (
                        (p2.tax_regime = 'Єдиний податок, група 2' AND p2.vat_status IN ('unknown', 'unregistered')) OR
                        (p2.tax_regime = 'Єдиний податок, група 3' AND p2.vat_status = 'unregistered')
                      )) IS TRUE)
                THEN t2.amount
                WHEN t2.kind = 'order_refund' THEN least(t2.amount, 0)
                ELSE 0
              END
            ) AS order_balance
            FROM accounting.money_transactions t2
            JOIN accounting.money_accounts a2 ON a2.id = t2.account_id
            LEFT JOIN ordering.order_manual_payments m2
              ON m2.id = t2.order_payment_id AND m2.order_id = t2.order_id AND m2.account_id = t2.account_id
            LEFT JOIN LATERAL (
              SELECT country, legal_form, tax_regime, vat_status
              FROM accounting.organization_tax_profiles
              WHERE org_id = a2.org_id AND effective_from <= t2.day
              ORDER BY effective_from DESC
              LIMIT 1
            ) p2 ON t2.kind = 'order_payment'
            WHERE t2.order_id = s.order_id
              AND a2.org_id = s.org_id
              AND t2.day <= s.day
          ) ob ON s.kind = 'order_refund' AND s.order_id IS NOT NULL AND s.supported AND s.sale_refund AND s.amount < 0
        ), dntrade_accounts AS (
          SELECT DISTINCT ON (ma.org_id, ma.kind) ma.org_id, ma.kind, ma.title
          FROM accounting.money_accounts ma
          WHERE NOT ma.is_archived
          ORDER BY ma.org_id, ma.kind, ma.id
        ), dntrade_legs AS (
          SELECT
            e.entry_id AS id,
            org.id AS org_id,
            e.day,
            e.tax_tx_kind AS kind,
            coalesce(acc.title, CASE WHEN e.account_kind = 'bank' THEN 'Банк (DNTrade)' ELSE 'Каса (DNTrade)' END) AS account,
            e.currency,
            e.tax_amount AS amount,
            e.tax_reference AS reference,
            e.document_id AS source_id,
            NULL::character varying(20) AS order_number,
            e.document_id,
            CASE
              WHEN (
                e.currency = 'UAH'
                AND tp.country = 'UA'
                AND tp.legal_form = 'ФОП'
                AND (
                    (tp.tax_regime = 'Єдиний податок, група 2' AND tp.vat_status IN ('unknown', 'unregistered')) OR
                    (tp.tax_regime = 'Єдиний податок, група 3' AND tp.vat_status = 'unregistered')
                )
              ) IS TRUE THEN e.tax_base_rule
              ELSE 'profile'
            END AS rule
          FROM accounting.dntrade_money_entries e
          JOIN accounting.references org
            ON org.kind = 'organization'
           AND org.source_account = 'valko-dntrade'
           AND nullif(btrim(org.source_id), '') IS NOT NULL
           AND lower(org.source_id) = e.org_src
          LEFT JOIN dntrade_accounts acc ON acc.org_id = org.id AND acc.kind = e.account_kind
          LEFT JOIN LATERAL (
            SELECT country, legal_form, tax_regime, vat_status
            FROM accounting.organization_tax_profiles
            WHERE org_id = org.id AND effective_from <= e.day
            ORDER BY effective_from DESC
            LIMIT 1
          ) tp ON true
          WHERE e.tax_base_rule IS NOT NULL
        )
        SELECT c.id, c.org_id, c.day, c.kind, c.account, c.currency, c.amount, c.reference, c.source_id, c.order_number, c.document_id, c.rule,
               CASE WHEN c.rule = 'review' THEN coalesce(v.treatment, c.rule) ELSE c.rule END AS treatment,
               v.proof, v.revision
        FROM classified c
        LEFT JOIN accounting.tax_income_reviews v ON v.transaction_id = c.id AND c.rule = 'review'
        UNION ALL
        SELECT dl.id, dl.org_id, dl.day, dl.kind, dl.account, dl.currency, dl.amount, dl.reference, dl.source_id, dl.order_number, dl.document_id, dl.rule,
               CASE WHEN dl.rule = 'review' THEN coalesce(dv.treatment, dl.rule) ELSE dl.rule END AS treatment,
               dv.proof, dv.revision
        FROM dntrade_legs dl
        LEFT JOIN accounting.tax_income_document_reviews dv ON dv.entry_id = dl.id AND dl.rule = 'review';

        CREATE OR REPLACE VIEW accounting.dntrade_partner_balances AS
        WITH opening_cutoff AS (
            SELECT r.day AS report_day
            FROM accounting.opening_reports o
            JOIN accounting.balance_reports r ON r.id = o.report_id
            WHERE o.source_account = 'valko-dntrade'
            LIMIT 1
        ),
        partner_map AS (
            SELECT lower(p.source_id) AS source_id_lower,
                   (array_agg(coalesce(p.merged_into, p.id)))[1] AS partner_id
            FROM accounting.partners p
            WHERE p.source_account = 'valko-dntrade'
              AND nullif(btrim(p.source_id), '') IS NOT NULL
            GROUP BY lower(p.source_id)
            HAVING count(*) = 1
        ),
        settlement_docs AS (
            SELECT coalesce(s.native_partner_id, pm.partner_id) AS partner_id,
                   org.id AS org_id,
                   s.currency,
                   s.day,
                   s.debit,
                   s.credit
            FROM accounting.dntrade_settlement_docs s
            LEFT JOIN partner_map pm
              ON s.native_partner_id IS NULL
             AND s.partner_ref_lower IS NOT NULL
             AND pm.source_id_lower = s.partner_ref_lower
            JOIN accounting.references org
              ON org.kind = 'organization'
             AND org.source_account = 'valko-dntrade'
             AND org.source_id IS NOT NULL
             AND lower(org.source_id) = s.org_src
            LEFT JOIN opening_cutoff oc ON true
            WHERE coalesce(s.native_partner_id, pm.partner_id) IS NOT NULL
              AND NOT (
                  s.is_uah
                  AND (
                      (oc.report_day IS NOT NULL AND s.day <= oc.report_day)
                      OR EXISTS (
                          SELECT 1
                          FROM accounting.partner_openings po
                          WHERE po.partner_id = coalesce(s.native_partner_id, pm.partner_id)
                            AND po.org_id = org.id
                            AND s.day <= po.day
                      )
                  )
              )
        )
        SELECT partner_id,
               org_id,
               currency,
               round(sum(debit - credit), 2) AS net_balance,
               count(*)::int AS doc_count,
               min(day) AS oldest_day
        FROM settlement_docs
        GROUP BY partner_id, org_id, currency
        HAVING round(sum(debit - credit), 2) <> 0;

        CREATE OR REPLACE VIEW accounting.dntrade_queue_documents AS
        WITH opening_cutoff AS (
            SELECT r.day AS report_day
            FROM accounting.opening_reports o
            JOIN accounting.balance_reports r ON r.id = o.report_id
            WHERE o.source_account = 'valko-dntrade'
            LIMIT 1
        ),
        partner_map AS (
            SELECT lower(p.source_id) AS source_id_lower,
                   (array_agg(coalesce(p.merged_into, p.id)))[1] AS partner_id
            FROM accounting.partners p
            WHERE p.source_account = 'valko-dntrade'
              AND nullif(btrim(p.source_id), '') IS NOT NULL
            GROUP BY lower(p.source_id)
            HAVING count(*) = 1
        ),
        scoped AS (
            SELECT s.document_id AS id,
                   coalesce(s.native_partner_id, pm.partner_id) AS partner_id,
                   org.id AS org_id,
                   s.currency,
                   s.debit,
                   s.credit,
                   s.queue_kind,
                   s.due
            FROM accounting.dntrade_settlement_docs s
            LEFT JOIN partner_map pm
              ON s.native_partner_id IS NULL
             AND s.partner_ref_lower IS NOT NULL
             AND pm.source_id_lower = s.partner_ref_lower
            JOIN accounting.references org
              ON org.kind = 'organization'
             AND org.source_account = 'valko-dntrade'
             AND org.source_id IS NOT NULL
             AND lower(org.source_id) = s.org_src
            LEFT JOIN opening_cutoff oc ON true
            WHERE coalesce(s.native_partner_id, pm.partner_id) IS NOT NULL
              AND NOT (
                  s.is_uah
                  AND (
                      (oc.report_day IS NOT NULL AND s.day <= oc.report_day)
                      OR EXISTS (
                          SELECT 1
                          FROM accounting.partner_openings po
                          WHERE po.partner_id = coalesce(s.native_partner_id, pm.partner_id)
                            AND po.org_id = org.id
                            AND s.day <= po.day
                      )
                  )
              )
        ),
        with_balance AS (
            SELECT id, partner_id, org_id, currency, queue_kind, due,
                   round(sum(debit - credit) OVER (PARTITION BY partner_id, org_id, currency), 2) AS net_balance
            FROM scoped
        )
        SELECT id, partner_id, org_id, currency, queue_kind, due::numeric AS due
        FROM with_balance
        WHERE (net_balance > 0 AND queue_kind = 'receivable')
           OR (net_balance < 0 AND queue_kind = 'payable');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER IF EXISTS maintain_dntrade_projections ON accounting.documents;
        DROP FUNCTION IF EXISTS accounting.sync_dntrade_document_projections();

        -- Restore previous views before dropping projection tables
        CREATE OR REPLACE VIEW accounting.invoice_operations AS
        SELECT d.id,d.status,d.kind,d.day,d.total,d.currency,d.native_partner_id AS partner_id,
            d.native_org_id AS org_id,d.native_store_id AS store_id,
            coalesce(p.paid,0)+coalesce(s.amount,0)+coalesce(g.amount,0) AS paid,
            CASE WHEN d.status='posted' THEN d.total-coalesce(p.paid,0)-coalesce(s.amount,0)-coalesce(g.amount,0) END AS due
        FROM accounting.documents d
        LEFT JOIN LATERAL (SELECT sum(amount) AS paid FROM accounting.invoice_payments WHERE document_id=d.id) p ON true
        LEFT JOIN LATERAL (SELECT sum(amount) AS amount FROM accounting.settlement_offsets WHERE receivable_document_id=d.id OR payable_document_id=d.id) s ON true
        LEFT JOIN LATERAL (SELECT sum(amount) AS amount FROM accounting.gift_certificate_redemptions WHERE sale_document_id=d.id) g ON true
        WHERE d.native_partner_id IS NOT NULL AND
          ((d.entity_type='invoice' AND d.kind IN ('in','out')) OR (d.entity_type IN ('customerReturn','supplierReturn') AND d.kind=d.entity_type));

        DROP VIEW IF EXISTS accounting.dntrade_queue_documents;
        DROP TABLE IF EXISTS accounting.dntrade_settlement_docs;
        DROP TABLE IF EXISTS accounting.dntrade_money_entries;
        DROP FUNCTION IF EXISTS accounting.parse_dntrade_timestamp(text, date);
        DROP FUNCTION IF EXISTS accounting.map_dntrade_expense_category(text, text, text);

        DROP INDEX IF EXISTS accounting.ix_inventory_lines_code_unit;
        CREATE INDEX IF NOT EXISTS ix_inventory_lines_code_unit
            ON accounting.inventory_lines (lower(code), report_id)
            WHERE nullif(btrim(unit), '') IS NOT NULL;

        DROP INDEX IF EXISTS accounting.ix_supplier_offers_active_partner;
        DROP INDEX IF EXISTS accounting.ix_recommendation_offers_last_purchase;
        DROP INDEX IF EXISTS accounting.ix_recommendation_offers_offered_at;
        DROP INDEX IF EXISTS accounting.ix_payout_statements_account_day;
        DROP INDEX IF EXISTS accounting.ix_gift_certificates_org_day;
        DROP INDEX IF EXISTS accounting.ix_payment_bills_day_created;
        DROP INDEX IF EXISTS accounting.ix_payment_bills_status_day_created;
        DROP INDEX IF EXISTS accounting.ix_partners_phone_digits_trgm;
        DROP INDEX IF EXISTS accounting.ix_money_transactions_order_id;
        DROP INDEX IF EXISTS accounting.ix_money_transactions_day_desc;
        DROP INDEX IF EXISTS accounting.ix_documents_crossdock_orders;
        DROP INDEX IF EXISTS accounting.ix_documents_native_transfers;
        DROP INDEX IF EXISTS accounting.ix_documents_draft_outgoing_day;
        DROP INDEX IF EXISTS accounting.ix_documents_dntrade_return_parent;
        DROP INDEX IF EXISTS accounting.ix_documents_dntrade_receipts_active_day;
        DROP INDEX IF EXISTS accounting.ix_documents_pos_org_shift;
        DROP INDEX IF EXISTS accounting.ix_documents_pos_sales_day;
        DROP INDEX IF EXISTS accounting.ix_documents_store_ids_gin;
        DROP INDEX IF EXISTS accounting.ix_documents_source_lower_org_id;
        DROP INDEX IF EXISTS accounting.ix_references_kind_source_lower_id;
        DROP INDEX IF EXISTS content.ix_service_requests_add_dirs;
        DROP INDEX IF EXISTS content.ix_service_requests_created_at_id;
        DROP INDEX IF EXISTS customers.ix_customers_email_trgm;
        DROP INDEX IF EXISTS customers.ix_customers_name_trgm;
        DROP INDEX IF EXISTS customers.ix_customers_created_at_id;
        DROP INDEX IF EXISTS ordering.ix_shop_activity_customer_occurred;
        DROP INDEX IF EXISTS ordering.ix_shop_activity_product_occurred;
        DROP INDEX IF EXISTS ordering.ix_carts_open_updated_at_id;
        DROP INDEX IF EXISTS ordering.ix_order_refunds_pending_created;
        DROP INDEX IF EXISTS ordering.ix_order_refunds_created_at_id;
        DROP INDEX IF EXISTS ordering.ix_order_items_product_id;
        DROP INDEX IF EXISTS ordering.ix_orders_lower_number;
        DROP INDEX IF EXISTS ordering.ix_orders_guest_upper_email;
        DROP INDEX IF EXISTS ordering.ix_orders_phone_created_at_id;
        DROP INDEX IF EXISTS ordering.ix_orders_created_at_id;
        DROP INDEX IF EXISTS price_benchmarks.ix_product_competitor_links_site_parsed;
        DROP INDEX IF EXISTS catalog.ix_redirects_created_at_id;
        DROP INDEX IF EXISTS catalog.ix_product_images_credit;
        DROP INDEX IF EXISTS catalog.ix_product_prices_sale;
        DROP INDEX IF EXISTS catalog.ix_product_stock_mode;
        DROP INDEX IF EXISTS catalog.ix_product_stock_store;
        DROP INDEX IF EXISTS catalog.ix_product_attributes_barcode_norm;
        DROP INDEX IF EXISTS catalog.ix_product_attributes_lower_name_value;
        DROP INDEX IF EXISTS catalog.ix_products_sku_compact;
        DROP INDEX IF EXISTS catalog.ix_products_archived_updated;
        DROP INDEX IF EXISTS catalog.ix_products_archived_created;
        DROP INDEX IF EXISTS catalog.ix_products_upper_brand;
        DROP INDEX IF EXISTS catalog.ix_products_visible_category;
        """);
}
