using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PoliValko.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PoliValkoDbContext))]
[Migration("20261203210000_CloseTaxMonth")]
public sealed class CloseTaxMonth : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE accounting.tax_period_guards (
            org_id uuid PRIMARY KEY REFERENCES accounting.references(id),
            generation bigint NOT NULL DEFAULT 0
        );
        INSERT INTO accounting.tax_period_guards(org_id) SELECT id FROM accounting.references WHERE kind='organization';
        CREATE TABLE accounting.tax_month_closures (
            org_id uuid REFERENCES accounting.references(id), month date CHECK(extract(day from month)=1),
            closed_at timestamptz NOT NULL DEFAULT clock_timestamp(), closed_by text NOT NULL,
            PRIMARY KEY(org_id,month)
        );
        CREATE TABLE accounting.tax_month_lines AS
            SELECT date_trunc('month',day)::date AS month,t.* FROM accounting.tax_income_register t WITH NO DATA;
        ALTER TABLE accounting.tax_month_lines ADD PRIMARY KEY(org_id,month,id),
            ADD FOREIGN KEY(org_id,month) REFERENCES accounting.tax_month_closures(org_id,month);
        CREATE VIEW accounting.tax_income_reporting AS
            SELECT t.* FROM accounting.tax_income_register t WHERE NOT EXISTS (
                SELECT FROM accounting.tax_month_closures c
                WHERE c.org_id=t.org_id AND c.month=date_trunc('month',t.day)::date)
            UNION ALL
            SELECT id,org_id,day,kind,account,currency,amount,reference,source_id,order_number,document_id,
                   rule,treatment,proof,revision FROM accounting.tax_month_lines;

        CREATE FUNCTION accounting.lock_tax_organization(owner_id uuid, closing boolean) RETURNS void
        LANGUAGE plpgsql AS $$
        BEGIN
            INSERT INTO accounting.tax_period_guards(org_id) VALUES(owner_id) ON CONFLICT DO NOTHING;
            IF closing THEN
                UPDATE accounting.tax_period_guards SET generation=generation+1 WHERE org_id=owner_id;
            ELSE
                PERFORM 1 FROM accounting.tax_period_guards WHERE org_id=owner_id FOR SHARE;
            END IF;
        END $$;

        CREATE FUNCTION accounting.check_tax_period(owner_id uuid, first_day date, last_day date) RETURNS void
        LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM accounting.lock_tax_organization(owner_id,false);
            IF EXISTS (SELECT FROM accounting.tax_month_closures WHERE org_id=owner_id
                AND month>=date_trunc('month',first_day)::date AND month<=last_day) THEN
                RAISE EXCEPTION USING ERRCODE='PV001', MESSAGE='Closed tax period';
            END IF;
        END $$;
        CREATE FUNCTION accounting.guard_money_period() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE owner_id uuid;
        BEGIN
            IF TG_OP <> 'INSERT' THEN
                SELECT org_id INTO STRICT owner_id FROM accounting.money_accounts WHERE id=OLD.account_id;
                PERFORM accounting.check_tax_period(owner_id,OLD.day,OLD.day);
            END IF;
            IF TG_OP <> 'DELETE' THEN
                SELECT org_id INTO STRICT owner_id FROM accounting.money_accounts WHERE id=NEW.account_id;
                PERFORM accounting.check_tax_period(owner_id,NEW.day,NEW.day);
            END IF;
            RETURN NULL;
        END $$;
        CREATE TRIGGER guard_tax_period AFTER INSERT OR UPDATE OR DELETE ON accounting.money_transactions
            FOR EACH ROW EXECUTE FUNCTION accounting.guard_money_period();

        CREATE FUNCTION accounting.guard_profile_period() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE next_day date;
        BEGIN
            IF TG_OP <> 'INSERT' THEN
                SELECT min(effective_from) INTO next_day FROM accounting.organization_tax_profiles
                    WHERE org_id=OLD.org_id AND id<>OLD.id AND effective_from>OLD.effective_from;
                PERFORM accounting.check_tax_period(OLD.org_id,OLD.effective_from,coalesce(next_day-1,'infinity'::date));
            END IF;
            IF TG_OP <> 'DELETE' THEN
                SELECT min(effective_from) INTO next_day FROM accounting.organization_tax_profiles
                    WHERE org_id=NEW.org_id AND id<>NEW.id AND effective_from>NEW.effective_from;
                PERFORM accounting.check_tax_period(NEW.org_id,NEW.effective_from,coalesce(next_day-1,'infinity'::date));
            END IF;
            RETURN NULL;
        END $$;
        CREATE TRIGGER guard_tax_profile_period AFTER INSERT OR UPDATE OR DELETE ON accounting.organization_tax_profiles
            FOR EACH ROW EXECUTE FUNCTION accounting.guard_profile_period();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER guard_tax_profile_period ON accounting.organization_tax_profiles;
        DROP FUNCTION accounting.guard_profile_period();
        DROP TRIGGER guard_tax_period ON accounting.money_transactions;
        DROP FUNCTION accounting.guard_money_period();
        DROP FUNCTION accounting.check_tax_period(uuid,date,date);
        DROP FUNCTION accounting.lock_tax_organization(uuid,boolean);
        DROP VIEW accounting.tax_income_reporting;
        DROP TABLE accounting.tax_month_lines,accounting.tax_month_closures,accounting.tax_period_guards;
        """);
}
