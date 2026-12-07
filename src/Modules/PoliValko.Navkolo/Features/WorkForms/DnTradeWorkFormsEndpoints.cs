using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Persistence;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Security.Permissions;
using PoliValko.Infrastructure.Text.Search;
using PoliValko.Infrastructure.Web;
using PoliValko.Navkolo.Features.SalesArchive;

namespace PoliValko.Navkolo.Features.WorkForms;

internal static class DnTradeWorkFormsEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static RouteGroupBuilder Map(RouteGroupBuilder console)
    {
        var group = console.MapGroup("/dntrade-work-forms").WithTags("Console").RequireStaff(PermissionKeys.DnTradeArchiveView);
        group.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(context);
        });

        RequireWorkFormAccess(group.MapGet("", List)).WithName("ConsoleListDnTradeWorkForms")
            .Produces<DnTradeWorkFormPageDto>().ProducesValidationProblem();
        RequireWorkFormAccess(group.MapGet("/{id:guid}", Detail)).WithName("ConsoleGetDnTradeWorkForm")
            .Produces<DnTradeWorkFormDto>().ProducesProblem(StatusCodes.Status404NotFound);
        RequireWorkFormAccess(group.MapPut("/{id:guid}", Save)).WithName("ConsoleSaveDnTradeWorkForm")
            .WithMetadata(new RequestSizeLimitAttribute(1024 * 1024))
            .Produces<DnTradeWorkFormDto>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        return console;
    }

    private static RouteHandlerBuilder RequireWorkFormAccess(RouteHandlerBuilder route) =>
        route.RequirePermission(PermissionKeys.DnTradeArchiveImport).RequirePermission(PermissionKeys.DnTradeArchiveOriginal);

    private static async Task<IResult> List(PoliValkoDbContext db, string? section, string? status, Guid? sourceRecordId,
        string? q, string? type = null, DateOnly? from = null, DateOnly? to = null, string? sort = null,
        int page = 1, int pageSize = 25, CancellationToken ct = default)
    {
        section = string.IsNullOrWhiteSpace(section) ? null : section.Trim();
        status = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
        type = string.IsNullOrWhiteSpace(type) ? null : type.Trim();
        sort = string.IsNullOrWhiteSpace(sort) ? "updated_desc" : sort.Trim().ToLowerInvariant();

        if (section is not null && !DnTradeWorkFormValidation.IsSection(section)) return Invalid("section", "Невідомий розділ форми.");
        if (status is not null && !DnTradeWorkFormValidation.IsStatus(status)) return Invalid("status", "Невідомий стан форми.");
        if (sourceRecordId == Guid.Empty) return Invalid("sourceRecordId", "Некоректний запис архіву.");
        if (from > to) return Invalid("to", "Кінцева дата має бути не раніше початкової.");
        if (pageSize is < 1 or > 100 || page < 1 || page - 1 > int.MaxValue / pageSize)
            return Invalid("page", "Некоректна сторінка або кількість записів на сторінці.");
        if (q is { Length: > 128 } || q?.Any(char.IsControl) == true) return Invalid("q", "Некоректний пошуковий запит.");
        if (sort is not ("updated_desc" or "updated_asc" or "date_desc" or "date_asc" or "title_asc" or "title_desc"))
            return Invalid("sort", "Допустимі значення: updated_desc, updated_asc, date_desc, date_asc, title_asc, title_desc.");

        List<DnTradeWorkFormItemDto> items;
        int total;

        if (string.IsNullOrWhiteSpace(q))
        {
            var forms = db.Set<DnTradeWorkForm>().AsNoTracking();
            if (section is not null) forms = forms.Where(x => x.Section == section);
            if (status is not null) forms = forms.Where(x => x.Status == status);
            if (type is not null) forms = forms.Where(x => x.Type == type);
            if (sourceRecordId is not null) forms = forms.Where(x => x.SourceRecordId == sourceRecordId);
            if (from is not null) forms = forms.Where(x => x.DocumentDate >= from);
            if (to is not null) forms = forms.Where(x => x.DocumentDate <= to);

            var ordered = sort switch
            {
                "updated_asc" => forms.OrderBy(x => x.UpdatedAt).ThenBy(x => x.Id),
                "date_desc" => forms.OrderByDescending(x => x.DocumentDate.HasValue).ThenByDescending(x => x.DocumentDate).ThenByDescending(x => x.UpdatedAt).ThenBy(x => x.Id),
                "date_asc" => forms.OrderByDescending(x => x.DocumentDate.HasValue).ThenBy(x => x.DocumentDate).ThenByDescending(x => x.UpdatedAt).ThenBy(x => x.Id),
                "title_asc" => forms.OrderBy(x => x.Title.ToLower()).ThenBy(x => x.Id),
                "title_desc" => forms.OrderByDescending(x => x.Title.ToLower()).ThenByDescending(x => x.Id),
                _ => forms.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id),
            };

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            total = await forms.CountAsync(ct);
            items = await ordered.Skip((page - 1) * pageSize).Take(pageSize)
                .Select(x => new DnTradeWorkFormItemDto(x.Id, x.Version, x.Section, x.Type, x.Status,
                    x.Title, x.DocumentDate, x.SourceRecordId, x.CreatedAt, x.UpdatedAt)).ToListAsync(ct);
            await tx.CommitAsync(ct);
        }
        else
        {
            var trimmed = q.Trim();
            var rawLower = trimmed.ToLowerInvariant();
            var terms = SqlSearch.Build(trimmed, new SearchQueryOptions(MaxTokens: 6, EnableSynonyms: false, EnableBarcodeParsing: false, AllowSingleLetterFallback: true));
            var requiredStems = terms.RequiredStems;
            var altStems = terms.AltStems;
            var translitStems = terms.TranslitStems;
            var homoglyphStems = terms.HomoglyphStems;
            var hasRequiredStems = requiredStems.Length > 0;
            var normFrom = SqlSearch.NormalizeFrom;
            var normTo = SqlSearch.NormalizeTo;
            var homoFrom = SqlSearch.HomoglyphFrom;
            var homoTo = SqlSearch.HomoglyphTo;

            var sqlForms = db.Database.SqlQuery<DnTradeWorkFormItemDto>($"""
                WITH base AS (
                    SELECT
                        w.id,
                        w.version,
                        w.section,
                        w.type,
                        w.status,
                        w.title,
                        w.document_date,
                        w.source_record_id,
                        w.created_at,
                        w.updated_at,
                        lower(concat_ws(' ',
                            w.title,
                            w.type,
                            w.section,
                            w.status,
                            coalesce(w.data::text, '')
                        )) AS raw_hay
                    FROM integration.dntrade_work_forms w
                    WHERE ({section}::text IS NULL OR w.section = {section}::text)
                      AND ({status}::text IS NULL OR w.status = {status}::text)
                      AND ({type}::text IS NULL OR w.type = {type}::text)
                      AND ({sourceRecordId}::uuid IS NULL OR w.source_record_id = {sourceRecordId}::uuid)
                      AND ({from}::date IS NULL OR w.document_date >= {from}::date)
                      AND ({to}::date IS NULL OR w.document_date <= {to}::date)
                )
                SELECT b.id, b.version, b.section, b.type, b.status, b.title, b.document_date, b.source_record_id, b.created_at, b.updated_at
                FROM base b
                WHERE (
                    strpos(b.raw_hay, {rawLower}) > 0
                    OR ({hasRequiredStems} AND NOT EXISTS (
                        SELECT 1 FROM unnest({requiredStems}) AS tok
                        WHERE strpos(translate(b.raw_hay, {normFrom}, {normTo}), tok) = 0
                    ))
                    OR (cardinality({altStems}) > 0 AND NOT EXISTS (
                        SELECT 1 FROM unnest({altStems}) AS tok
                        WHERE strpos(translate(b.raw_hay, {normFrom}, {normTo}), tok) = 0
                    ))
                    OR (cardinality({translitStems}) > 0 AND NOT EXISTS (
                        SELECT 1 FROM unnest({translitStems}) AS tok
                        WHERE strpos(translate(b.raw_hay, {normFrom}, {normTo}), tok) = 0
                    ))
                    OR (cardinality({homoglyphStems}) > 0 AND NOT EXISTS (
                        SELECT 1 FROM unnest({homoglyphStems}) AS tok
                        WHERE strpos(translate(translate(b.raw_hay, {normFrom}, {normTo}), {homoFrom}, {homoTo}), tok) = 0
                    ))
                )
                """);

            var orderedSql = sort switch
            {
                "updated_asc" => sqlForms.OrderBy(x => x.UpdatedAt).ThenBy(x => x.Id),
                "date_desc" => sqlForms.OrderByDescending(x => x.DocumentDate.HasValue).ThenByDescending(x => x.DocumentDate).ThenByDescending(x => x.UpdatedAt).ThenBy(x => x.Id),
                "date_asc" => sqlForms.OrderByDescending(x => x.DocumentDate.HasValue).ThenBy(x => x.DocumentDate).ThenByDescending(x => x.UpdatedAt).ThenBy(x => x.Id),
                "title_asc" => sqlForms.OrderBy(x => x.Title.ToLower()).ThenBy(x => x.Id),
                "title_desc" => sqlForms.OrderByDescending(x => x.Title.ToLower()).ThenByDescending(x => x.Id),
                _ => sqlForms.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id),
            };

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            total = await sqlForms.CountAsync(ct);
            items = await orderedSql.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            await tx.CommitAsync(ct);
        }

        return TypedResults.Ok(new DnTradeWorkFormPageDto(items, page, pageSize, total));
    }

    private static async Task<IResult> Detail(Guid id, PoliValkoDbContext db, CancellationToken ct)
    {
        var form = await db.Set<DnTradeWorkForm>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return form is null ? Problems.NotFound("dntrade.work_form_not_found", "Робочу форму не знайдено") : TypedResults.Ok(ToDto(form));
    }

    private static async Task<IResult> Save(Guid id, SaveDnTradeWorkFormRequest request, PoliValkoDbContext db,
        IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        if (id == Guid.Empty) return Invalid("id", "Некоректний ідентифікатор форми.");
        var errors = DnTradeWorkFormValidation.Validate(request);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var formKey = $"dntrade.work-form:{id:N}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({formKey}, 0))", ct);
        var form = await db.Set<DnTradeWorkForm>().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (request.ExpectedVersion != form?.Version) return VersionConflict();
        if (form?.Status == "archived")
            return Problems.Create(StatusCodes.Status409Conflict, "dntrade.work_form_archived", "Архівовану форму не можна змінити");
        if (form?.Version == int.MaxValue) return VersionConflict();

        if (request.SourceRecordId is { } sourceId && !await db.Set<DnTradeArchiveRecord>().AnyAsync(x => x.Id == sourceId, ct))
            return Invalid("sourceRecordId", "Пов’язаний запис архіву не знайдено.");

        var previousStatus = form?.Status;
        var now = time.GetUtcNow();
        var data = JsonSerializer.Serialize(request.Data, Json);
        if (form is null)
        {
            form = new DnTradeWorkForm
            {
                Id = id, Version = 1, Section = request.Section, Type = request.Type, Status = request.Status, Title = request.Title,
                DocumentDate = request.DocumentDate, SourceRecordId = request.SourceRecordId, CreatedAt = now, UpdatedAt = now, Data = data,
            };
            db.Set<DnTradeWorkForm>().Add(form);
        }
        else
        {
            form.Version++;
            form.Section = request.Section;
            form.Type = request.Type;
            form.Status = request.Status;
            form.Title = request.Title;
            form.DocumentDate = request.DocumentDate;
            form.SourceRecordId = request.SourceRecordId;
            form.UpdatedAt = now;
            form.Data = data;
        }

        audit.Record(previousStatus is null ? "dntrade.work_form_created" : "dntrade.work_form_updated", "DnTradeWorkForm", id.ToString(),
            new { form.Version, form.Section, form.Type, form.Status, form.SourceRecordId, PreviousStatus = previousStatus });
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VersionConflict();
        }

        return TypedResults.Ok(ToDto(form));
    }

    private static DnTradeWorkFormDto ToDto(DnTradeWorkForm form) => new(form.Id, form.Version, form.Section, form.Type, form.Status,
        form.Title, form.DocumentDate, form.SourceRecordId, form.CreatedAt, form.UpdatedAt,
        JsonSerializer.Deserialize<DnTradeWorkFormData>(form.Data, Json) ?? throw new InvalidOperationException("Work form data is missing."));

    private static IResult VersionConflict() => Problems.Create(StatusCodes.Status409Conflict, "dntrade.work_form_version_conflict",
        "Робочу форму вже змінено", "Оновіть форму перед збереженням.");

    private static IResult Invalid(string field, string message) => TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
