using PoliValko.Console.Features.Reports;
using PoliValko.SharedKernel;

namespace PoliValko.UnitTests.Console;

public sealed class ReportPeriodTests
{
    private static readonly DateOnly Wednesday = new(2026, 12, 9);

    [Fact]
    public void Defaults_to_today_previous_period_and_all_channels()
    {
        var (query, errors) = ReportPeriod.Resolve(null, null, null, null, null, null, Wednesday);

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.Preset.ShouldBe(ReportPresets.Today);
        query.From.ShouldBe(Wednesday);
        query.To.ShouldBe(Wednesday);
        query.Days.ShouldBe(1);
        query.Compare.ShouldBe(ReportCompareModes.PreviousPeriod);
        query.CompareFrom.ShouldBe(new DateOnly(2026, 12, 8));
        query.CompareTo.ShouldBe(new DateOnly(2026, 12, 8));
        query.Channel.ShouldBe(ReportChannels.All);
    }

    [Fact]
    public void Date_without_preset_resolves_as_day_preset()
    {
        var target = new DateOnly(2026, 11, 20);
        var (query, errors) = ReportPeriod.Resolve(null, target, null, null, null, null, Wednesday);

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.Preset.ShouldBe(ReportPresets.Day);
        query.From.ShouldBe(target);
        query.To.ShouldBe(target);
        query.Days.ShouldBe(1);
        query.CompareFrom.ShouldBe(new DateOnly(2026, 11, 19));
        query.CompareTo.ShouldBe(new DateOnly(2026, 11, 19));
    }

    [Fact]
    public void Yesterday_preset_targets_previous_day_and_compares_to_two_days_ago()
    {
        var (query, errors) = ReportPeriod.Resolve("yesterday", null, null, null, null, null, Wednesday);

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.From.ShouldBe(new DateOnly(2026, 12, 8));
        query.To.ShouldBe(new DateOnly(2026, 12, 8));
        query.Days.ShouldBe(1);
        query.CompareFrom.ShouldBe(new DateOnly(2026, 12, 7));
        query.CompareTo.ShouldBe(new DateOnly(2026, 12, 7));
    }

    [Theory]
    [InlineData(2026, 12, 7, 2026, 12, 7, 1)] // Monday -> Mon..Mon
    [InlineData(2026, 12, 9, 2026, 12, 7, 3)] // Wednesday -> Mon..Wed
    [InlineData(2026, 12, 13, 2026, 12, 7, 7)] // Sunday -> Mon..Sun
    public void Week_preset_starts_on_kyiv_monday(int y, int m, int d, int expectedFromY, int expectedFromM, int expectedFromD, int expectedDays)
    {
        var today = new DateOnly(y, m, d);
        var (query, errors) = ReportPeriod.Resolve("week", null, null, null, "previous_week", null, today);

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.From.ShouldBe(new DateOnly(expectedFromY, expectedFromM, expectedFromD));
        query.To.ShouldBe(today);
        query.Days.ShouldBe(expectedDays);
        query.CompareFrom.ShouldBe(query.From.AddDays(-7));
        query.CompareTo.ShouldBe(today.AddDays(-7));
    }

    [Fact]
    public void Last_week_preset_spans_previous_monday_through_sunday()
    {
        // Wednesday 2026-12-09 -> current week starts Mon 2026-12-07 -> last week is Mon 2026-11-30..Sun 2026-12-06
        var (query, errors) = ReportPeriod.Resolve("last_week", null, null, null, "previous_period", null, Wednesday);

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.From.ShouldBe(new DateOnly(2026, 11, 30));
        query.To.ShouldBe(new DateOnly(2026, 12, 6));
        query.Days.ShouldBe(7);
        query.CompareFrom.ShouldBe(new DateOnly(2026, 11, 23));
        query.CompareTo.ShouldBe(new DateOnly(2026, 11, 29));
    }

    [Fact]
    public void Rolling_presets_compute_inclusive_day_counts()
    {
        var (last7, err7) = ReportPeriod.Resolve("last_7d", null, null, null, "previous_period", null, Wednesday);
        err7.ShouldBeEmpty();
        last7!.From.ShouldBe(new DateOnly(2026, 12, 3));
        last7.To.ShouldBe(Wednesday);
        last7.Days.ShouldBe(7);
        last7.CompareFrom.ShouldBe(new DateOnly(2026, 11, 26));
        last7.CompareTo.ShouldBe(new DateOnly(2026, 12, 2));

        var (last30, err30) = ReportPeriod.Resolve("last_30d", null, null, null, "none", "pos", Wednesday);
        err30.ShouldBeEmpty();
        last30!.From.ShouldBe(Wednesday.AddDays(-29));
        last30.To.ShouldBe(Wednesday);
        last30.Days.ShouldBe(30);
        last30.CompareFrom.ShouldBeNull();
        last30.CompareTo.ShouldBeNull();
        last30.Channel.ShouldBe(ReportChannels.Pos);
    }

    [Fact]
    public void Compare_previous_year_preserves_exact_day_count_across_leap_day()
    {
        // Leap day 2024-02-29..2024-03-02 (3 days) compared to previous year -> 2023-02-28..2023-03-02 (3 days)
        var (query, errors) = ReportPeriod.Resolve(
            "custom",
            null,
            new DateOnly(2024, 2, 29),
            new DateOnly(2024, 3, 2),
            "previous_year",
            "all",
            Wednesday);

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.Days.ShouldBe(3);
        query.CompareFrom.ShouldBe(new DateOnly(2023, 2, 28));
        query.CompareTo.ShouldBe(new DateOnly(2023, 3, 2));
        (query.CompareTo!.Value.DayNumber - query.CompareFrom!.Value.DayNumber + 1).ShouldBe(query.Days);
    }

    [Fact]
    public void Compare_previous_year_for_full_leap_year_does_not_overlap_current_period()
    {
        var (query, errors) = ReportPeriod.Resolve(
            "custom",
            null,
            new DateOnly(2024, 1, 1),
            new DateOnly(2024, 12, 31),
            "previous_year",
            "all",
            Wednesday);

        errors.ShouldBeEmpty();
        query.ShouldNotBeNull();
        query.Days.ShouldBe(366);
        query.CompareFrom.ShouldBe(new DateOnly(2023, 1, 1));
        query.CompareTo.ShouldBe(new DateOnly(2023, 12, 31));
        query.CompareTo!.Value.ShouldBeLessThan(query.From);
    }

    [Fact]
    public void Rejects_invalid_presets_compare_channel_and_custom_bounds()
    {
        var (q1, e1) = ReportPeriod.Resolve("invalid", null, null, null, "bad", "bogus", Wednesday);
        q1.ShouldBeNull();
        e1.ShouldContainKey("preset");
        e1.ShouldContainKey("compare");
        e1.ShouldContainKey("channel");

        var (q2, e2) = ReportPeriod.Resolve("day", null, null, null, null, null, Wednesday);
        q2.ShouldBeNull();
        e2.ShouldContainKey("date");

        var (q3, e3) = ReportPeriod.Resolve("custom", null, new DateOnly(2026, 5, 10), new DateOnly(2026, 5, 1), null, null, Wednesday);
        q3.ShouldBeNull();
        e3.ShouldContainKey("to");

        var (q4, e4) = ReportPeriod.Resolve("custom", null, new DateOnly(2025, 1, 1), new DateOnly(2026, 1, 2), null, null, Wednesday);
        q4.ShouldBeNull();
        e4.ShouldContainKey("to");

        var (q5, e5) = ReportPeriod.Resolve("custom", null, new DateOnly(2025, 1, 1), new DateOnly(2026, 1, 1), null, null, Wednesday);
        e5.ShouldBeEmpty();
        q5.ShouldNotBeNull();
        q5.Days.ShouldBe(366);
    }

    [Fact]
    public void Kyiv_day_boundaries_handle_dst_transitions_accurately()
    {
        // Ukraine spring-forward: last Sunday of March 2026 is 2026-03-29 (23-hour day in Europe/Kyiv)
        var springForward = new DateOnly(2026, 3, 29);
        var start = KyivTime.StartOfDay(springForward);
        var nextStart = KyivTime.StartOfDay(springForward.AddDays(1));
        (nextStart - start).ShouldBe(TimeSpan.FromHours(23));
        KyivTime.DateOf(start).ShouldBe(springForward);
        KyivTime.DateOf(nextStart.AddTicks(-1)).ShouldBe(springForward);

        // Ukraine fall-back: last Sunday of October 2026 is 2026-10-25 (25-hour day in Europe/Kyiv)
        var fallBack = new DateOnly(2026, 10, 25);
        var fallStart = KyivTime.StartOfDay(fallBack);
        var fallNext = KyivTime.StartOfDay(fallBack.AddDays(1));
        (fallNext - fallStart).ShouldBe(TimeSpan.FromHours(25));
        KyivTime.DateOf(fallStart).ShouldBe(fallBack);
        KyivTime.DateOf(fallNext.AddTicks(-1)).ShouldBe(fallBack);
    }
}
