using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261204150000_ExpenseConstructor")]
public sealed class ExpenseConstructor : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.expense_categories (
            id uuid PRIMARY KEY,
            title text NOT NULL,
            group_name text NOT NULL DEFAULT 'Операційні',
            is_owner_draw boolean NOT NULL DEFAULT false,
            is_recurring boolean NOT NULL DEFAULT false,
            monthly_plan numeric(14,2) NOT NULL DEFAULT 0 CHECK (monthly_plan >= 0 AND monthly_plan = round(monthly_plan, 2)),
            default_account_id uuid NULL REFERENCES accounting.money_accounts(id),
            sort_order integer NOT NULL DEFAULT 0,
            is_archived boolean NOT NULL DEFAULT false,
            created_at timestamptz NOT NULL DEFAULT now(),
            created_by text NOT NULL,
            updated_at timestamptz NOT NULL DEFAULT now(),
            updated_by text NOT NULL
        );
        CREATE UNIQUE INDEX ux_expense_categories_title_lower
            ON accounting.expense_categories (lower(title));
        CREATE INDEX ix_expense_categories_order
            ON accounting.expense_categories (is_archived, is_owner_draw, sort_order, title);

        ALTER TABLE accounting.money_transactions
            ADD COLUMN IF NOT EXISTS expense_category_id uuid NULL REFERENCES accounting.expense_categories(id);
        CREATE INDEX IF NOT EXISTS ix_money_transactions_expense_category
            ON accounting.money_transactions (expense_category_id)
            WHERE expense_category_id IS NOT NULL;

        CREATE TABLE accounting.expense_month_plans (
            month char(7) PRIMARY KEY CHECK (month ~ '^\d{4}-\d{2}$'),
            target_amount numeric(14,2) NULL CHECK (target_amount IS NULL OR (target_amount >= 0 AND target_amount = round(target_amount, 2))),
            gross_profit_manual numeric(14,2) NULL CHECK (gross_profit_manual IS NULL OR (gross_profit_manual >= 0 AND gross_profit_manual = round(gross_profit_manual, 2))),
            note text NULL,
            updated_at timestamptz NOT NULL DEFAULT now(),
            updated_by text NOT NULL
        );

        INSERT INTO accounting.expense_categories
            (id, title, group_name, is_owner_draw, is_recurring, monthly_plan, sort_order, created_by, updated_by)
        VALUES
            ('9a71c501-0001-4000-8000-000000000001', 'Оренда приміщення', 'Приміщення', false, true, 0, 10, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000002', 'Комунальні платежі та інтернет', 'Приміщення', false, true, 0, 20, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000003', 'Зарплата персоналу', 'Зарплати', false, true, 0, 30, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000004', 'Податки ФОП', 'Податки', false, true, 0, 40, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000005', 'Податки за найманих', 'Податки', false, true, 0, 50, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000006', 'Поточні витрати на магазин', 'Магазин і доставки', false, false, 0, 60, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000007', 'Доставки', 'Магазин і доставки', false, false, 0, 70, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000008', 'Програмне забезпечення (Навколо, Checkbox)', 'Сервіси й банк', false, true, 0, 80, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000009', 'Послуги зв’язку', 'Сервіси й банк', false, true, 0, 90, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000010', 'Комісія банку', 'Сервіси й банк', false, false, 0, 100, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000011', 'Комісія еквайрингу', 'Сервіси й банк', false, false, 0, 110, 'system', 'system'),
            ('9a71c501-0001-4000-8000-000000000012', 'Власні потреби власника', 'Власні потреби', true, false, 0, 200, 'system', 'system')
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS accounting.expense_month_plans;
        DROP INDEX IF EXISTS accounting.ix_money_transactions_expense_category;
        ALTER TABLE accounting.money_transactions DROP COLUMN IF EXISTS expense_category_id;
        DROP TABLE IF EXISTS accounting.expense_categories;
        """);
}
