using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PoliValko.Infrastructure.Organic;
using PoliValko.Infrastructure.Settings;

namespace PoliValko.UnitTests.Console;

public sealed class OrganicSyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static IConfiguration Config(string? env = "production", string? prop = "123") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SEO_GOOGLE_ENABLED"] = "1", ["VERCEL_ENV"] = env, ["SEO_GA4_PROPERTY_ID"] = prop,
        }).Build();

    [Theory]
    [InlineData(1, 4)]
    [InlineData(7, 3)]
    public void Six_am_in_Kyiv_follows_the_local_clock(int month, int utcHour) =>
        OrganicWorker.Scheduled(new DateOnly(2026, month, 1)).UtcDateTime.Hour.ShouldBe(utcHour);

    [Fact]
    public async Task Disabled_or_preview_environment_cannot_read_production_snapshots()
    {
        var store = new Store();
        var result = await OrganicReport.ReadAsync(Config("preview"), store, Ct);
        result.Configured.ShouldBeFalse();
        (await OrganicReport.ReadAsync(new ConfigurationBuilder().Build(), store, Ct)).Configured.ShouldBeFalse();
        store.Reads.ShouldBe(0);
        OrganicReport.Key(Config()).ShouldNotBe(OrganicReport.Key(Config(prop: "456")));
    }

    [Fact]
    public async Task Failed_source_keeps_old_data_and_is_the_only_source_retried_after_restart()
    {
        var config = Config();
        var clock = new Clock();
        var store = new Store();
        var oldGa = JsonSerializer.SerializeToElement(new { updated = "2026-12-11", pages = new { } });
        await store.SaveAsync(OrganicReport.Key(config), new OrganicReport(true, true, Ga: oldGa), "test", Ct);
        var handler = new Analytics { Fail = "ga" };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://analytics/") };
        OrganicSync Sync() => new(http, store, config, clock, NullLogger<OrganicSync>.Instance);
        (await Sync().RunAsync(Ct)).ShouldBeFalse();
        var report = await OrganicReport.ReadAsync(config, store, Ct);
        report.Failed.ShouldBe(["ga"]);
        report.Ga!.Value.GetProperty("updated").GetString().ShouldBe("2026-12-11");
        handler.Calls.ShouldBe(["search", "ga", "inspection", "inspection"]);
        handler.Fail = null;
        (await Sync().RunAsync(Ct)).ShouldBeFalse();
        handler.Calls.Count.ShouldBe(4);
        clock.Utc += TimeSpan.FromHours(3);
        (await Sync().RunAsync(Ct)).ShouldBeTrue();
        (await Sync().RunAsync(Ct)).ShouldBeTrue();
        handler.Calls.ShouldBe(["search", "ga", "inspection", "inspection", "ga"]);
        (await OrganicReport.ReadAsync(config, store, Ct)).Failed!.ShouldBeEmpty();
    }

    [Fact]
    public async Task Gsc_only_resumes_a_saved_inspection_batch_without_repeating_search()
    {
        var clock = new Clock();
        var store = new Store();
        var handler = new Analytics { Fail = "second-batch" };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://analytics/") };
        var config = Config(prop: null);
        var sync = new OrganicSync(http, store, config, clock, NullLogger<OrganicSync>.Instance);
        (await sync.RunAsync(Ct)).ShouldBeFalse();
        var report = await OrganicReport.ReadAsync(config, store, Ct);
        report.Failed.ShouldBe(["inspection"]);
        report.GaEnabled.ShouldBeFalse();
        report.Inspection!.Value.GetProperty("total").GetInt32().ShouldBe(11);
        clock.Utc += TimeSpan.FromHours(3);
        handler.Fail = null;
        (await sync.RunAsync(Ct)).ShouldBeTrue();
        handler.Calls.ShouldBe(["search", "inspection", "inspection", "inspection"]);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = new(2026, 12, 13, 5, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Utc;
    }

    private sealed class Store : ISettingsStore
    {
        public int Reads { get; private set; }
        private readonly Dictionary<string, string> _values = [];
        public Task<T?> GetAsync<T>(string key, CancellationToken ct, bool useCache = true)
        {
            useCache.ShouldBeFalse();
            Reads++;
            return Task.FromResult(_values.TryGetValue(key, out var value) ? JsonSerializer.Deserialize<T>(value) : default);
        }

        public Task SaveAsync<T>(string key, T value, string updatedBy, CancellationToken ct)
        {
            _values[key] = JsonSerializer.Serialize(value);
            return Task.CompletedTask;
        }
    }

    private sealed class Analytics : HttpMessageHandler
    {
        public string? Fail { get; set; }
        public List<string> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.RequestUri!.AbsolutePath.ShouldBe("/organic/collect");
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var source = body.GetProperty("source").GetString()!;
            var date = body.GetProperty("day").GetString();
            var resume = body.GetProperty("previous").ValueKind == JsonValueKind.Object;
            Calls.Add(source);
            if (source == Fail || resume && Fail == "second-batch")
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (source == "ga") body.GetProperty("property").GetString().ShouldBe("123");
            object result = source == "inspection"
                ? new { pages = new { }, total = 11, @checked = date, updated = resume ? date : null }
                : new { pages = new { }, start = "2026-11-12", end = "2026-12-09", updated = date };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }
    }
}
