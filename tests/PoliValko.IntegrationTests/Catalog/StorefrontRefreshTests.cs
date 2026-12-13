using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Persistence;

namespace PoliValko.IntegrationTests;

[Collection(nameof(StableStorefrontCatalog))]
public sealed class StorefrontRefreshTests(ApiFactory api)
{
    [Fact]
    public async Task Refresh_coalesces_import_batches_and_excludes_products_hidden_before_publication()
    {
        var ct = TestContext.Current.CancellationToken;
        var index = api.Services.GetRequiredService<CatalogSearchIndex>();
        async Task<string?> PollAsync(string? pending) =>
            await api.WithDbAsync(db => index.RefreshStorefrontAsync(db, pending, ct));

        var builds = new List<string>();
        var gauges = new Dictionary<string, int>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == "PoliValko.Catalog.Search"
                && ReferenceEquals(instrument.Meter.Scope, api.Services.GetRequiredService<IMeterFactory>()))
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (instrument.Name != "storefront.index.build.duration") return;
            var labels = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            builds.Add($"{labels["trigger"]}:{labels["outcome"]}");
        });
        listener.SetMeasurementEventCallback<int>((instrument, value, _, _) => gauges[instrument.Name] = value);
        listener.Start();

        var token = $"fresh{Guid.NewGuid():N}"[..12];
        var hidden = await api.AddProductAsync("vse-dlia-roslyn", token, 100m);
        var initial = await api.WithDbAsync(db => index.SearchStorefrontProductsAsync(db, token, null, ct));
        initial.Hits.Select(h => h.Key).ShouldContain(hidden.Id);
        (await PollAsync(null)).ShouldBeNull();

        var added = await api.AddProductAsync("vse-dlia-roslyn", token, 120m);
        var first = await PollAsync(null);
        first.ShouldNotBeNull();
        await api.WithDbAsync(db => db.Set<Product>().Where(p => p.Id == hidden.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsVisible, false), ct));
        var second = await PollAsync(first);
        second.ShouldNotBeNull();
        second.ShouldNotBe(first);
        (await PollAsync(second)).ShouldBeNull();

        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/categories/search?q=garden");
        request.Headers.Add(SqlCommandCounter.Header, token);
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        SqlCommandCounter.Of(token).ShouldBe(1);

        var refreshed = await api.WithDbAsync(db => index.SearchStorefrontProductsAsync(db, token, null, ct));
        refreshed.Hits.Select(h => h.Key).ShouldContain(added.Id);
        refreshed.Hits.Select(h => h.Key).ShouldNotContain(hidden.Id);
        listener.RecordObservableInstruments();
        builds.ShouldBe(["request:published", "refresh:published"]);
        gauges["storefront.index.resident"].ShouldBe(1);
        gauges["storefront.index.building"].ShouldBe(0);
    }
}
