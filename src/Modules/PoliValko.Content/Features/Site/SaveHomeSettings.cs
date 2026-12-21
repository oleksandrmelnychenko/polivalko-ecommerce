using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PoliValko.Infrastructure.Audit;
using PoliValko.Infrastructure.Security;
using PoliValko.Infrastructure.Settings;
using PoliValko.Infrastructure.Storefront;

namespace PoliValko.Content.Features.Site;

internal static class SaveHomeSettings
{
    public const int AnnouncementLength = 160;
    public const int LinkLength = 300;
    public const int ItemTitleLength = 80;
    public const int ItemTextLength = 300;
    public const int VisitTextLength = 200;

    public static async Task<Results<Ok<HomeSettingsDto>, ValidationProblem>> HandleAsync(
        HomeSettingsDto request,
        ISettingsStore settings,
        IAuditLog audit,
        IStorefrontCache storefront,
        HttpContext http,
        CancellationToken ct)
    {
        var errors = Validate(request, out var value);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var before = await HomeSettingsStore.LoadAsync(settings, ct);
        audit.Record("site.home_updated", "SiteHome", null, new { before, after = value });
        await settings.SaveAsync(HomeSettingsStore.SettingsKey, value, http.User.StaffName(), ct);
        await storefront.InvalidateAsync([StorefrontTags.Content, StorefrontTags.Site, StorefrontTags.Home], ct);
        return TypedResults.Ok(value);
    }

    public static Dictionary<string, string[]> Validate(HomeSettingsDto request, out HomeSettingsDto value)
    {
        var errors = new Dictionary<string, string[]>();
        var blocks = (request.Blocks ?? []).Where(b => b is not null).ToList();
        var unknown = blocks.Select(b => b.Key).Where(k => !HomeSettingsStore.BlockKeys.Contains(k)).ToList();
        if (unknown.Count > 0)
        {
            errors["blocks"] = [$"Невідомі блоки: {string.Join(", ", unknown)}."];
        }
        else if (blocks.DistinctBy(b => b.Key).Count() != blocks.Count)
        {
            errors["blocks"] = ["Кожен блок має бути в списку один раз."];
        }

        var rawAnnouncements = request.Announcements is { Count: > 0 }
            ? request.Announcements.Where(a => a is not null).ToList()
            : [request.Announcement ?? HomeSettingsStore.Defaults.Announcement];

        if (rawAnnouncements.Count > HomeSettingsStore.MaxAnnouncements)
        {
            errors["announcements"] = [$"Не більше {HomeSettingsStore.MaxAnnouncements} оголошень у смузі."];
        }

        var validatedAnnouncements = new List<HomeAnnouncementDto>(rawAnnouncements.Count);
        for (var i = 0; i < rawAnnouncements.Count; i++)
        {
            var item = rawAnnouncements[i];
            var prefix = request.Announcements is { Count: > 0 } ? $"announcements[{i}]" : "announcement";
            var text = item.Text?.Trim() ?? string.Empty;
            if (text.Length > AnnouncementLength)
            {
                errors[$"{prefix}.text"] = [$"Оголошення має бути не довшим за {AnnouncementLength} символів."];
            }
            else if (item.IsActive && text.Length == 0)
            {
                errors[$"{prefix}.text"] = ["Вкажіть текст оголошення або вимкніть його."];
            }

            var link = SiteLinks.Clean(item.Link);
            if (link is not null && (link.Length > LinkLength || !SiteLinks.IsValid(link)))
            {
                errors[$"{prefix}.link"] = [SiteLinks.InvalidMessage];
            }

            if (item.StartsAt is { } startsAt && item.EndsAt is { } endsAt && endsAt < startsAt)
            {
                errors[$"{prefix}.endsAt"] = ["Дата завершення не може бути ранішою за дату початку."];
            }

            var badge = string.IsNullOrWhiteSpace(item.Badge) ? null : item.Badge.Trim();
            if (badge is { Length: > 24 })
            {
                errors[$"{prefix}.badge"] = ["Бейдж має бути не довшим за 24 символи."];
            }

            var buttonLabel = string.IsNullOrWhiteSpace(item.ButtonLabel) ? null : item.ButtonLabel.Trim();
            if (buttonLabel is { Length: > 32 })
            {
                errors[$"{prefix}.buttonLabel"] = ["Підпис кнопки має бути не довшим за 32 символи."];
            }

            var theme = HomeSettingsStore.NormalizeTheme(item.Theme);
            var isActive = item.IsActive && !validatedAnnouncements.Any(a => a.IsActive);
            validatedAnnouncements.Add(new HomeAnnouncementDto(
                text, link, isActive, item.StartsAt, item.EndsAt, theme, badge, buttonLabel, item.Dismissible));
        }

        var interval = HomeSettingsStore.NormalizeInterval(request.AnnouncementIntervalSeconds);

        var perks = Items(errors, "perks", request.Perks);
        var steps = Items(errors, "steps", request.Steps);
        var visitTitle = request.Visit?.Title?.Trim() ?? string.Empty;
        var visitText = request.Visit?.Text?.Trim() ?? string.Empty;
        if (visitTitle.Length is 0 or > ItemTitleLength)
        {
            errors["visit.title"] = [$"Вкажіть заголовок блоку до {ItemTitleLength} символів."];
        }

        if (visitText.Length > VisitTextLength)
        {
            errors["visit.text"] = [$"Текст має бути не довшим за {VisitTextLength} символів."];
        }

        var primaryAnnouncement = validatedAnnouncements.FirstOrDefault() ?? HomeSettingsStore.Defaults.Announcement;
        value = HomeSettingsStore.Normalize(new HomeSettingsDto(
            blocks,
            primaryAnnouncement,
            perks,
            steps,
            new HomeItemDto(visitTitle, visitText),
            validatedAnnouncements,
            interval));
        return errors;
    }

    private static List<HomeItemDto> Items(Dictionary<string, string[]> errors, string field, IReadOnlyList<HomeItemDto>? items)
    {
        var list = (items ?? []).Where(i => i is not null).ToList();
        if (list.Count > HomeSettingsStore.MaxItems)
        {
            errors[field] = [$"Не більше {HomeSettingsStore.MaxItems} пунктів."];
        }

        var result = new List<HomeItemDto>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var title = list[i].Title?.Trim() ?? string.Empty;
            var text = list[i].Text?.Trim() ?? string.Empty;
            if (title.Length is 0 or > ItemTitleLength)
            {
                errors[$"{field}[{i}].title"] = [$"Вкажіть заголовок до {ItemTitleLength} символів."];
            }

            if (text.Length > ItemTextLength)
            {
                errors[$"{field}[{i}].text"] = [$"Текст має бути не довшим за {ItemTextLength} символів."];
            }

            result.Add(new HomeItemDto(title, text));
        }

        return result;
    }
}
