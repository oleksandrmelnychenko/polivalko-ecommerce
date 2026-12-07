namespace PoliValko.Console.Features.Reports;

internal static class ReportPresets
{
    public const string Today = "today";
    public const string Yesterday = "yesterday";
    public const string Week = "week";
    public const string LastWeek = "last_week";
    public const string Last7Days = "last_7d";
    public const string Last30Days = "last_30d";
    public const string Day = "day";
    public const string Custom = "custom";

    public static readonly string[] All =
    [
        Today,
        Yesterday,
        Week,
        LastWeek,
        Last7Days,
        Last30Days,
        Day,
        Custom,
    ];
}

internal static class ReportCompareModes
{
    public const string PreviousPeriod = "previous_period";
    public const string PreviousWeek = "previous_week";
    public const string PreviousYear = "previous_year";
    public const string None = "none";

    public static readonly string[] All =
    [
        PreviousPeriod,
        PreviousWeek,
        PreviousYear,
        None,
    ];
}

internal static class ReportChannels
{
    public const string All = "all";
    public const string Online = "online";
    public const string Pos = "pos";
    public const string Wholesale = "wholesale";

    public static readonly string[] Values =
    [
        All,
        Online,
        Pos,
        Wholesale,
    ];
}

internal sealed record ResolvedReportQuery(
    string Preset,
    DateOnly From,
    DateOnly To,
    int Days,
    string Compare,
    DateOnly? CompareFrom,
    DateOnly? CompareTo,
    string Channel);

internal static class ReportPeriod
{
    public const int MaxDays = 366;
    public const int MinYear = 2000;
    public const int MaxYear = 2100;

    public static (ResolvedReportQuery? Query, Dictionary<string, string[]> Errors) Resolve(
        string? preset,
        DateOnly? date,
        DateOnly? from,
        DateOnly? to,
        string? compare,
        string? channel,
        DateOnly today)
    {
        Dictionary<string, string[]> errors = [];

        var normalizedPreset = Normalize(preset);
        if (normalizedPreset is null)
        {
            if (date.HasValue)
            {
                normalizedPreset = ReportPresets.Day;
            }
            else if (from.HasValue || to.HasValue)
            {
                normalizedPreset = ReportPresets.Custom;
            }
            else
            {
                normalizedPreset = ReportPresets.Today;
            }
        }
        else if (!ReportPresets.All.Contains(normalizedPreset, StringComparer.Ordinal))
        {
            errors["preset"] = [$"Допустимі значення: {string.Join(", ", ReportPresets.All)}."];
        }

        var normalizedCompare = Normalize(compare) ?? ReportCompareModes.PreviousPeriod;
        if (!ReportCompareModes.All.Contains(normalizedCompare, StringComparer.Ordinal))
        {
            errors["compare"] = [$"Допустимі значення: {string.Join(", ", ReportCompareModes.All)}."];
        }

        var normalizedChannel = Normalize(channel) ?? ReportChannels.All;
        if (!ReportChannels.Values.Contains(normalizedChannel, StringComparer.Ordinal))
        {
            errors["channel"] = [$"Допустимі значення: {string.Join(", ", ReportChannels.Values)}."];
        }

        DateOnly resolvedFrom = today;
        DateOnly resolvedTo = today;

        if (!errors.ContainsKey("preset"))
        {
            switch (normalizedPreset)
            {
                case ReportPresets.Today:
                    resolvedFrom = today;
                    resolvedTo = today;
                    break;
                case ReportPresets.Yesterday:
                    resolvedFrom = today.AddDays(-1);
                    resolvedTo = today.AddDays(-1);
                    break;
                case ReportPresets.Week:
                    resolvedFrom = StartOfKyivWeek(today);
                    resolvedTo = today;
                    break;
                case ReportPresets.LastWeek:
                {
                    var thisMonday = StartOfKyivWeek(today);
                    resolvedFrom = thisMonday.AddDays(-7);
                    resolvedTo = thisMonday.AddDays(-1);
                    break;
                }
                case ReportPresets.Last7Days:
                    resolvedFrom = today.AddDays(-6);
                    resolvedTo = today;
                    break;
                case ReportPresets.Last30Days:
                    resolvedFrom = today.AddDays(-29);
                    resolvedTo = today;
                    break;
                case ReportPresets.Day:
                    if (!date.HasValue)
                    {
                        errors["date"] = ["Для режиму day потрібно вказати параметр date (YYYY-MM-DD)."];
                    }
                    else if (date.Value.Year < MinYear || date.Value.Year > MaxYear)
                    {
                        errors["date"] = [$"Дата має бути в межах {MinYear}–{MaxYear} років."];
                    }
                    else
                    {
                        resolvedFrom = date.Value;
                        resolvedTo = date.Value;
                    }

                    break;
                case ReportPresets.Custom:
                    if (!from.HasValue)
                    {
                        errors["from"] = ["Для довільного періоду потрібно вказати дату початку from."];
                    }

                    if (!to.HasValue)
                    {
                        errors["to"] = ["Для довільного періоду потрібно вказати дату завершення to."];
                    }

                    if (from.HasValue && to.HasValue)
                    {
                        if (from.Value.Year < MinYear || from.Value.Year > MaxYear)
                        {
                            errors["from"] = [$"Дата має бути в межах {MinYear}–{MaxYear} років."];
                        }

                        if (to.Value.Year < MinYear || to.Value.Year > MaxYear)
                        {
                            errors["to"] = [$"Дата має бути в межах {MinYear}–{MaxYear} років."];
                        }

                        if (!errors.ContainsKey("from") && !errors.ContainsKey("to"))
                        {
                            if (from.Value > to.Value)
                            {
                                errors["to"] = ["Дата завершення to не може бути раніше за дату початку from."];
                            }
                            else
                            {
                                var span = to.Value.DayNumber - from.Value.DayNumber + 1;
                                if (span > MaxDays)
                                {
                                    errors["to"] = [$"Період не може перевищувати {MaxDays} днів."];
                                }
                                else
                                {
                                    resolvedFrom = from.Value;
                                    resolvedTo = to.Value;
                                }
                            }
                        }
                    }

                    break;
            }
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var days = resolvedTo.DayNumber - resolvedFrom.DayNumber + 1;
        var (compareFrom, compareTo) = ComputeComparison(resolvedFrom, resolvedTo, days, normalizedCompare);

        return (
            new ResolvedReportQuery(
                normalizedPreset,
                resolvedFrom,
                resolvedTo,
                days,
                normalizedCompare,
                compareFrom,
                compareTo,
                normalizedChannel),
            errors);
    }

    public static DateOnly StartOfKyivWeek(DateOnly day)
    {
        var daysSinceMonday = ((int)day.DayOfWeek + 6) % 7;
        return day.AddDays(-daysSinceMonday);
    }

    private static (DateOnly? From, DateOnly? To) ComputeComparison(DateOnly from, DateOnly to, int days, string compare) =>
        compare switch
        {
            ReportCompareModes.PreviousPeriod => (from.AddDays(-days), from.AddDays(-1)),
            ReportCompareModes.PreviousWeek => (from.AddDays(-7), to.AddDays(-7)),
            ReportCompareModes.PreviousYear => ComputePreviousYear(from, days),
            ReportCompareModes.None => (null, null),
            _ => (null, null),
        };

    private static (DateOnly From, DateOnly To) ComputePreviousYear(DateOnly from, int days)
    {
        var compareFrom = from.AddYears(-1);
        var compareTo = compareFrom.AddDays(days - 1);
        if (compareTo >= from)
        {
            compareTo = from.AddDays(-1);
        }

        return (compareFrom, compareTo);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}
