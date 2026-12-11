using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record ImportPayoutCsv(string Csv);
public sealed record PayoutResult(string Reference, decimal Net, int Lines, bool PreviouslyImported);
public sealed record PayoutHistoryRow(Guid Id, string Reference, DateOnly Day, decimal Net, decimal Fees, int Lines, string Orders);

internal static class AcquiringStatements
{
    private sealed record Line(string Kind, string Order, Guid? Source, decimal Amount);
    private sealed record Batch(string Reference, DateOnly Day, decimal Net, Line[] Lines, string Fingerprint);
    private sealed record Existing(Guid Id, string Fingerprint);
    private sealed record Movement(Guid Id, decimal Amount, string? Number, DateOnly Day);
    private const int MaxRows = 1000;
    private static readonly string[] Header = ["payout_id", "date", "kind", "order_number", "source_id", "amount"];

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/accounts/{id:guid}/payout-statements", Import).WithName("ConsoleImportPayoutStatements")
            .RequirePermission(PermissionKeys.AccountingPay).Produces<List<PayoutResult>>();
        group.MapGet("/accounts/{id:guid}/payout-statements", History).WithName("ConsolePayoutHistory")
            .RequirePermission(PermissionKeys.FinanceAccountsView)
            .Produces<RegisterPage<PayoutHistoryRow>>();
    }

    private static async Task<IResult> History(Guid id, PoliValkoDbContext db, CancellationToken ct, int page = 1, int? pageSize = null)
    {
        if (page is < 1 or > 1_000_000) return Results.BadRequest();
        var size = pageSize ?? 50;
        if (size is < 1 or > 200) return Results.BadRequest();
        var offset = (page - 1) * size;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var rows = await db.Database.SqlQuery<PayoutHistoryRow>($"""
            SELECT s.id,s.reference,s.day,s.net,count(*)::int AS lines,
                coalesce(-sum(t.amount) FILTER (WHERE t.kind='expense'),0) AS fees,
                coalesce(string_agg(DISTINCT o.number,', ' ORDER BY o.number),'') AS orders
            FROM accounting.payout_statements s JOIN accounting.payout_lines l ON l.statement_id=s.id
            JOIN accounting.money_transactions t ON t.id=l.transaction_id LEFT JOIN ordering.orders o ON o.id=t.order_id
            WHERE s.account_id={id} GROUP BY s.id ORDER BY s.day DESC,s.reference,s.id DESC LIMIT {size} OFFSET {offset}
            """).ToListAsync(ct);
        var count = await db.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT s.id)::int AS "Value"
            FROM accounting.payout_statements s
            JOIN accounting.payout_lines l ON l.statement_id=s.id
            JOIN accounting.money_transactions t ON t.id=l.transaction_id
            WHERE s.account_id={id}
            """).SingleAsync(ct);
        return Results.Ok(new RegisterPage<PayoutHistoryRow>(rows, count));
    }

    private static List<Batch> Parse(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv) || csv.Length > 512_000) throw new FormatException("Оберіть файл CSV у кодуванні UTF-8 розміром до 500 КБ.");
        using var parser = new TextFieldParser(new StringReader(csv.TrimStart('\uFEFF'))) { HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(";");
        if (!(parser.ReadFields() ?? []).SequenceEqual(Header))
            throw new FormatException("Заголовок CSV має збігатися зі зразком.");
        var rows = new List<(string Reference, DateOnly Day, Line Line)>();
        while (!parser.EndOfData)
        {
            var n = parser.LineNumber;
            var c = parser.ReadFields();
            if (c is not { Length: 6 } || rows.Count >= MaxRows || c[0].Length is 0 or > 100 ||
                !DateOnly.TryParseExact(c[1],"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day) ||
                !decimal.TryParse(c[5].Replace(',','.'),NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out var amount) || Math.Abs(amount) > 9_999_999_999.99m || decimal.Round(amount,2)!=amount)
                throw new FormatException($"Перевірте формат, дату й суму в рядку {n}. Файл може містити до {MaxRows} рядків.");
            Guid? source = Guid.TryParse(c[4],out var parsed) && parsed != Guid.Empty ? parsed : null;
            var valid = c[2] switch {
                "payout" => c[3]=="" && c[4]=="",
                "payment" => c[3].Length is > 0 and <= 80 && source.HasValue && amount > 0,
                "refund" => c[3].Length is > 0 and <= 80 && source.HasValue && amount < 0,
                "fee" => c[3]=="" && (c[4]=="" || source.HasValue) && amount < 0,
                _ => false
            };
            if (!valid) throw new FormatException($"Некоректна операція, документ, код джерела або знак суми у рядку {n}.");
            rows.Add((c[0],day,new Line(c[2],c[3],source,amount)));
        }
        if (rows.Count == 0) throw new FormatException("Виписка порожня.");
        var batches = new List<Batch>();
        foreach (var group in rows.GroupBy(r=>r.Reference).OrderBy(g=>g.Key,StringComparer.Ordinal))
        {
            var totals = group.Where(r=>r.Line.Kind=="payout").ToList();
            var lines = group.Select(r=>r.Line).Where(l=>l.Kind!="payout").OrderBy(l=>l.Kind,StringComparer.Ordinal)
                .ThenBy(l=>l.Source).ToArray();
            if (totals.Count!=1 || group.Select(r=>r.Day).Distinct().Count()!=1 || !lines.Any(l=>l.Kind!="fee") ||
                lines.Count(l=>l.Kind=="fee")>1 || lines.Where(l=>l.Source.HasValue).GroupBy(l=>l.Source).Any(g=>g.Count()>1) ||
                lines.Sum(l=>l.Amount)!=totals[0].Line.Amount)
                throw new FormatException($"Виплата {group.Key}: перевірте дату, підсумок, одну сумарну комісію та повторені операції.");
            var total = totals[0];
            var canonical = JsonSerializer.Serialize(new {total.Day, Lines=lines.Select(l=>new {l.Kind,l.Order,l.Source,Amount=l.Amount.ToString("F2",CultureInfo.InvariantCulture)})});
            batches.Add(new(group.Key,total.Day,total.Line.Amount,lines,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))));
        }
        return batches;
    }

    private static async Task<IResult> Import(Guid id, ImportPayoutCsv request, HttpContext http,
        PoliValkoDbContext db, IAuditLog audit, CancellationToken ct)
    {
        List<Batch> batches;
        try { batches = Parse(request.Csv); }
        catch (FormatException e) { return Results.BadRequest(new { title=e.Message }); }
        catch (MalformedLineException e) { return Results.BadRequest(new { title=$"Незакриті лапки або неправильний рядок CSV №{e.LineNumber}." }); }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Match the lock order used by manual card allocation: payment/refund source, then bank account.
        var lines = batches.SelectMany(b=>b.Lines).ToArray();
        var payments = lines.Where(l=>l.Kind=="payment").Select(l=>l.Source!.Value).ToArray();
        var refunds = lines.Where(l=>l.Kind=="refund").Select(l=>l.Source!.Value).ToArray();
        await db.Database.ExecuteSqlAsync($"SELECT payment_id FROM accounting.card_payment_sources WHERE payment_id=ANY({payments}) ORDER BY payment_id FOR UPDATE",ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM ordering.order_refunds WHERE id=ANY({refunds}) ORDER BY id FOR UPDATE",ct);
        var account = await MoneyAccounts.LoadAccountAsync(db,id,true,ct);
        if (account is null || account.Kind!="bank" || account.Currency!="UAH")
            return Conflict("Оберіть банківський рахунок у гривнях.");
        // A refund can arrive in a different payout from its original receipt. Resolve
        // the receipts first, regardless of the order of payouts in the file.
        foreach (var source in payments.Distinct())
        {
            var allocation = await MoneyAccounts.AllocateInTransaction("card_payment",source,new(id),http,db,audit,ct);
            if (allocation is not IStatusCodeHttpResult { StatusCode: 200 })
                return Conflict($"Карткову оплату {source} не знайдено або віднесено до іншого рахунку.");
        }
        var results = new List<PayoutResult>();
        foreach (var batch in batches)
        {
            var existing = await db.Database.SqlQuery<Existing>($"""
                SELECT id,fingerprint FROM accounting.payout_statements WHERE account_id={id} AND reference={batch.Reference}
                """).SingleOrDefaultAsync(ct);
            if (existing is not null)
            {
                if (existing.Fingerprint!=batch.Fingerprint) return Conflict($"Виплату {batch.Reference} уже імпортовано з іншими даними.");
                results.Add(new(batch.Reference,batch.Net,batch.Lines.Length,true));
                continue;
            }
            if (account.IsArchived || batch.Day<account.OpeningDay) return Conflict("Рахунок закритий або виплата передує його відкриттю.");
            var statementId = Guid.CreateVersion7();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounting.payout_statements(id,account_id,reference,day,net,fingerprint,created_by)
                VALUES({statementId},{id},{batch.Reference},{batch.Day},{batch.Net},{batch.Fingerprint},{http.User.StaffName()})
                """,ct);
            foreach (var line in batch.Lines.OrderBy(l=>l.Kind=="payment"?0:l.Kind=="refund"?1:2))
            {
                Guid entry;
                if (line.Kind=="fee")
                {
                    var expenses = await db.Database.SqlQuery<Movement>($"""
                        SELECT id,day,amount,NULL::text AS number FROM accounting.money_transactions
                        WHERE account_id={id} AND kind='expense' AND category='Комісія еквайрингу'
                          AND (({line.Source}::uuid IS NOT NULL AND id={line.Source}::uuid)
                            OR ({line.Source}::uuid IS NULL AND reference={batch.Reference})) FOR UPDATE
                        """).ToListAsync(ct);
                    if (expenses.Count>1 || expenses.Count==1 && (expenses[0].Amount!=line.Amount || expenses[0].Day!=batch.Day) ||
                        expenses.Count==0 && line.Source.HasValue) return Conflict($"Комісія {batch.Reference} не збігається з витратою банку.");
                    entry = expenses.Count==1 ? expenses[0].Id : Guid.CreateVersion7();
                    if (expenses.Count==0)
                        await db.Database.ExecuteSqlAsync($"""
                            INSERT INTO accounting.money_transactions(id,account_id,day,kind,amount,category,reference,created_by)
                            VALUES({entry},{id},{batch.Day},'expense',{line.Amount},'Комісія еквайрингу',{batch.Reference},{http.User.StaffName()})
                            """,ct);
                }
                else
                {
                    var kind = line.Kind=="payment" ? "card_payment" : "card_refund";
                    if (kind=="card_refund")
                    {
                        var allocated = await MoneyAccounts.AllocateInTransaction(kind,line.Source!.Value,new(id),http,db,audit,ct);
                        if (allocated is not IStatusCodeHttpResult { StatusCode: 200 })
                            return Conflict($"Не вдалося рознести повернення для {line.Order}. Перевірте код повернення та рахунок оплати.");
                    }
                    var movement = await db.Database.SqlQuery<Movement>($"""
                        SELECT t.id,t.day,t.amount,o.number FROM accounting.money_transactions t JOIN ordering.orders o ON o.id=t.order_id
                        WHERE t.account_id={id} AND (({kind}='card_payment' AND t.order_payment_id={line.Source}) OR
                            ({kind}='card_refund' AND t.order_refund_id={line.Source}))
                        """).SingleAsync(ct);
                    if (movement.Amount!=line.Amount || movement.Number!=line.Order || movement.Day>batch.Day)
                        return Conflict($"Сума, дата або номер замовлення {line.Order} не відповідає підтвердженій операції.");
                    entry=movement.Id;
                }
                var linked = await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO accounting.payout_lines(transaction_id,statement_id) VALUES({entry},{statementId})
                    ON CONFLICT(transaction_id) DO NOTHING
                    """,ct);
                if (linked!=1) return Conflict($"Рух у виплаті {batch.Reference} вже звірено з іншою виплатою.");
            }
            audit.Record("accounting.payout_imported","PayoutStatement",statementId.ToString(),new {accountId=id,batch.Reference,batch.Net});
            results.Add(new(batch.Reference,batch.Net,batch.Lines.Length,false));
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(results);
    }

    private static IResult Conflict(string detail) => Results.Problem(detail:detail,statusCode:409);
}
