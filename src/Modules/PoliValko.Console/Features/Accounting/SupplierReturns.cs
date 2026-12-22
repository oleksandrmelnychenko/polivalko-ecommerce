using System.Data;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;

namespace PoliValko.Console.Features.Accounting;

public sealed record SupplierReturnSelection(int Position, decimal Quantity);
public sealed record SupplierReturnDraft(Guid Id, Guid ReceiptId, DateOnly Day, string Reason, List<SupplierReturnSelection> Lines);
public sealed record SupplierReturnChange(string Revision, SupplierReturnDraft Draft);
public sealed record SupplierReturnConfirmation(string Revision);
public sealed record SupplierReturnSourceLine(int Position, Guid ProductId, string Title, string? Sku, decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal Price,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal Total,
    decimal ReturnedQuantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal ReturnedAmount, decimal RemainingQuantity,
    decimal WarehouseQuantity, decimal ReservedQuantity, bool Archived);
public sealed record SupplierReturnSummary(Guid Id, string Number, DateOnly Day, string Status,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal Total, string Reason);
public sealed record SupplierReturnSource(Guid ReceiptId, string Number, DateOnly Day, string Status, Guid PartnerId, string Partner,
    Guid OrgId, string Organization, Guid StoreId, string Store, List<SupplierReturnSourceLine> Lines, List<SupplierReturnSummary> Returns);
public sealed record SupplierReturnLine(int Position, decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal Amount);
public sealed record SupplierReturnState(Guid Id, Guid ReceiptId, string ReceiptNumber, string Number, DateOnly Day, string Status, string Reason,
    string Revision, [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal Total,
    List<SupplierReturnLine> Lines, string CreatedBy, DateTimeOffset CreatedAt,
    string? PostedBy, DateTimeOffset? PostedAt, string? CancelledBy, DateTimeOffset? CancelledAt);

internal static partial class SupplierReturns
{
    private sealed record Receipt(Guid ReceiptId, string Number, DateOnly Day, string Status, Guid PartnerId, string Partner,
        Guid OrgId, string Organization, Guid StoreId, string Store);
    private sealed record ReturnHeader(Guid Id, Guid ReceiptId, string ReceiptNumber, string Number, DateOnly Day, string Status,
        string Reason, string Revision, decimal Total, string CreatedBy, DateTimeOffset CreatedAt, string? PostedBy, DateTimeOffset? PostedAt,
        string? CancelledBy, DateTimeOffset? CancelledAt);

    internal static void Map(RouteGroupBuilder group, RouteGroupBuilder admin)
    {
        group.MapGet("/documents/{receiptId:guid}/supplier-returns", Source).WithName("ConsoleSupplierReturnSource").Produces<SupplierReturnSource>();
        var returns = group.MapGroup("/supplier-returns");
        returns.MapGet("/{id:guid}", State).WithName("ConsoleSupplierReturnState").Produces<SupplierReturnState>();
        returns.MapPost("", Create).WithName("ConsoleCreateSupplierReturn").RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        returns.MapPut("/{id:guid}", Edit).WithName("ConsoleEditSupplierReturn").RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        admin.MapDelete("/supplier-returns/{id:guid}", Delete).WithName("ConsoleDeleteSupplierReturn").RequirePermission(PermissionKeys.AccountingEdit).Produces<Guid>();
        returns.MapPost("/{id:guid}/post", Post).WithName("ConsolePostSupplierReturn").RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
        admin.MapPost("/supplier-returns/{id:guid}/unpost", Unpost).WithName("ConsoleUnpostSupplierReturn").RequirePermission(PermissionKeys.AccountingPost).Produces<Guid>();
    }

    private static IResult Conflict(string detail) => Results.Problem(detail: detail, statusCode: StatusCodes.Status409Conflict);
    private static IResult Invalid(string detail) => Results.Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private static Task<Receipt?> FindReceipt(PoliValkoDbContext db, Guid receiptId, CancellationToken ct) =>
        db.Database.SqlQuery<Receipt>($"""
            SELECT d.id AS receipt_id,d.number,d.day,d.status,d.native_partner_id AS partner_id,p.title AS partner,
                d.native_org_id AS org_id,o.title AS organization,d.native_store_id AS store_id,s.title AS store
            FROM accounting.documents d JOIN accounting.partners p ON p.id=d.native_partner_id
            JOIN accounting.references o ON o.id=d.native_org_id JOIN accounting.references s ON s.id=d.native_store_id
            WHERE d.id={receiptId} AND d.source_account='polivalko-native' AND d.entity_type='invoice' AND d.kind='in'
            """).SingleOrDefaultAsync(ct);

    private static Task<List<SupplierReturnSourceLine>> SourceLines(PoliValkoDbContext db, Guid receiptId, CancellationToken ct) =>
        db.Database.SqlQuery<SupplierReturnSourceLine>($"""
            WITH accepted AS (
                SELECT l.source_position,sum(l.quantity) AS quantity,sum(l.amount) AS amount
                FROM accounting.supplier_returns r JOIN accounting.documents d ON d.id=r.document_id AND d.status='posted'
                JOIN accounting.supplier_return_lines l ON l.document_id=r.document_id WHERE r.receipt_id={receiptId} GROUP BY l.source_position
            )
            SELECT line.n::int AS position,p.id AS product_id,line.v->'product'->>'title' AS title,line.v->'product'->>'sku' AS sku,
                (line.v->>'quantity')::numeric AS quantity,(line.v->>'price')::numeric AS price,(line.v->>'total')::numeric AS total,
                coalesce(a.quantity,0) AS returned_quantity,coalesce(a.amount,0) AS returned_amount,
                (line.v->>'quantity')::numeric-coalesce(a.quantity,0) AS remaining_quantity,
                coalesce(w.quantity,0) AS warehouse_quantity,coalesce(s.reserved_quantity,0) AS reserved_quantity,p.is_archived AS archived
            FROM accounting.documents d CROSS JOIN LATERAL jsonb_array_elements(d.details->'products') WITH ORDINALITY line(v,n)
            JOIN catalog.products p ON p.id=(line.v->'product'->>'id')::uuid
            LEFT JOIN accepted a ON a.source_position=line.n
            LEFT JOIN accounting.warehouse_stock w ON (w.org_id,w.store_id,w.product_id)=(d.native_org_id,d.native_store_id,p.id)
            LEFT JOIN catalog.product_stock s ON (s.warehouse_org_id,s.warehouse_store_id,s.product_id)=(d.native_org_id,d.native_store_id,p.id)
            WHERE d.id={receiptId} ORDER BY line.n
            """).ToListAsync(ct);

    private static Task<ReturnHeader?> Find(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<ReturnHeader>($"""
            SELECT d.id,r.receipt_id,o.number AS receipt_number,d.number,d.day,d.status,r.reason,md5(d.details::text) AS revision,d.total,
                r.created_by,r.created_at,r.posted_by,r.posted_at,r.cancelled_by,r.cancelled_at
            FROM accounting.supplier_returns r JOIN accounting.documents d ON d.id=r.document_id
            JOIN accounting.documents o ON o.id=r.receipt_id WHERE r.document_id={id}
            """).SingleOrDefaultAsync(ct);

    private static Task<List<SupplierReturnLine>> Lines(PoliValkoDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<SupplierReturnLine>($"""
            SELECT source_position AS position,quantity,amount FROM accounting.supplier_return_lines WHERE document_id={id} ORDER BY source_position
            """).ToListAsync(ct);

    private static async Task<IResult> Source(Guid receiptId, PoliValkoDbContext db, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var s = await FindReceipt(db, receiptId, ct);
        if (s is null || (s.Status != "posted" && !await http.IsStaffAdminAsync(ct))) return Results.NotFound();
        var lines = await SourceLines(db, receiptId, ct);
        var returns = await db.Database.SqlQuery<SupplierReturnSummary>($"""
            SELECT d.id,d.number,d.day,d.status,d.total,r.reason FROM accounting.supplier_returns r
            JOIN accounting.documents d ON d.id=r.document_id WHERE r.receipt_id={receiptId} ORDER BY r.created_at,d.id
            """).ToListAsync(ct);
        return Results.Ok(new SupplierReturnSource(s.ReceiptId,s.Number,s.Day,s.Status,s.PartnerId,s.Partner,s.OrgId,s.Organization,
            s.StoreId,s.Store,lines,returns));
    }

    private static async Task<IResult> State(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var r = await Find(db, id, ct);
        if (r is null) return Results.NotFound();
        return Results.Ok(new SupplierReturnState(r.Id,r.ReceiptId,r.ReceiptNumber,r.Number,r.Day,r.Status,r.Reason,r.Revision,r.Total,
            await Lines(db,id,ct),r.CreatedBy,r.CreatedAt,r.PostedBy,r.PostedAt,r.CancelledBy,r.CancelledAt));
    }
}
