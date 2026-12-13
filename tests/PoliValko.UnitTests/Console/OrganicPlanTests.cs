using System.Text.Json;
using PoliValko.Catalog.Features.Console.Products;

namespace PoliValko.UnitTests.Console;

public sealed class OrganicPlanTests
{
    [Fact]
    public void Embedded_plan_has_unique_groups_and_valid_public_targets()
    {
        using var stream = typeof(OrganicCatalog).Assembly.GetManifestResourceStream("OrganicPlan.json");
        stream.ShouldNotBeNull();
        using var document = JsonDocument.Parse(stream);
        var plan = document.RootElement;
        var ids = new HashSet<string>();
        var queries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in plan.GetProperty("groups").EnumerateArray())
        {
            ids.Add(group.GetProperty("id").GetString()!).ShouldBeTrue();
            group.GetProperty("path").GetString()!.ShouldMatch("^/(?:[a-z0-9-]+(?:/[a-z0-9-]+){0,2})?$");
            var list = group.GetProperty("queries");
            list.GetArrayLength().ShouldBeGreaterThan(0);
            foreach (var query in list.EnumerateArray())
                queries.Add(query.GetProperty("text").GetString()!).ShouldBeTrue();
        }
        ids.Count.ShouldBeGreaterThan(0);
        foreach (var overlap in plan.GetProperty("overlaps").EnumerateArray())
        {
            ids.ShouldContain(overlap.GetProperty("a").GetString()!);
            ids.ShouldContain(overlap.GetProperty("b").GetString()!);
        }
    }
}
