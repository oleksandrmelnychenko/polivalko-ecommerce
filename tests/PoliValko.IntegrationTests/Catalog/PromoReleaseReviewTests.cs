using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PoliValko.Catalog.Domain;
using PoliValko.Catalog.Features.Console.Promotions;
using PoliValko.Catalog.Features.Storefront;
using PoliValko.Content.Features.Site;
using PoliValko.SharedKernel;

namespace PoliValko.IntegrationTests;

public sealed class PromoReleaseReviewTests(ApiFactory api) : IAsyncDisposable
{
    private readonly List<Guid> testGroups = [];

    private async Task<(Category Root, Category Child, Category Leaf)> CreateGroupsAsync()
    {
        return await api.WithDbAsync(async db =>
        {
            var parentId = await db.Set<Category>().Where(c => c.Slug == "ruchnyi-instrument")
                .Select(c => c.Id).SingleAsync(Ct);
            Category Group(Guid parent) => new() { Id = Guid.NewGuid(), ParentId = parent, Name = Token(), Slug = Token() };
            var root = Group(parentId);
            var child = Group(root.Id);
            var leaf = Group(child.Id);
            db.AddRange(root, child, leaf);
            await db.SaveChangesAsync(Ct);
            testGroups.AddRange([leaf.Id, child.Id, root.Id]);
            return (root, child, leaf);
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (testGroups.Count == 0) return;
        await api.WithDbAsync(async db =>
        {
            await db.Set<Product>().Where(p => testGroups.Contains(p.CategoryId)).ExecuteDeleteAsync(Ct);
            foreach (var id in testGroups)
                await db.Set<Category>().Where(c => c.Id == id).ExecuteDeleteAsync(Ct);
            return true;
        });
    }

    const string Root = "/api/v1/console/catalog/promotions";
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    static string Token() => "test" + Guid.NewGuid().ToString("N")[..8];
    async Task<Product> New(decimal price, decimal? cost, decimal? old = null)
    {
        var p = await api.AddProductAsync("ruchnyi-instrument", Token(), price, oldPrice: old);
        if (cost is { } amount) await api.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"INSERT INTO accounting.product_last_costs(product_id,price,source_account) VALUES ({p.Id},{amount},'polivalko-native')", Ct));
        return p;
    }
    static BulkDiscountRequest Discount(Product p) => new(null, [p.Id], null, 40m, FloorMode: "margin", Rounding: "none");
    static async Task<BulkDiscountPreviewDto> Preview(HttpClient a, BulkDiscountRequest r) =>
        await (await a.PostAsJsonAsync(Root + "/discount-preview", r, Ct)).ReadAsync<BulkDiscountPreviewDto>();
    static async Task<BulkDiscountRequest> Confirm(HttpClient a, BulkDiscountRequest r)
    {
        var preview = await Preview(a, r);
        return r with
        {
            CustomPrices = preview.Items.Where(x => x.Status is "apply" or "clamped")
            .ToDictionary(x => x.ProductId, x => x.ProposedPrice)
        };
    }

    static async Task<BulkDiscountApplyResult> Apply(HttpClient a, BulkDiscountRequest r)
    {
        var confirmed = await Confirm(a, r);
        return await (await a.PostAsJsonAsync(Root + "/discount-apply", confirmed, Ct)).ReadAsync<BulkDiscountApplyResult>();
    }

    Task<int> Expire(DateOnly today) =>
        api.WithScopeAsync(s => s.GetRequiredService<BulkDiscountExpiry>().ExpireAsync(today, Ct));

    Task<ProductPrice> Price(Product p) => api.WithDbAsync(db => db.Set<ProductPrice>().AsNoTracking().SingleAsync(x => x.ProductId == p.Id, Ct));

    [Fact]
    public async Task Floor_rounds_up_before_saving_and_revert_restores_regular()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(160, 100);
        foreach (var (mode, expected) in new[] { ("markup", 125m), ("margin", 133.34m) })
        {
            foreach (var round in new[] { "none", "int", "5", "10", "9" })
            {
                var r = Discount(p) with { FloorMode = mode, Rounding = round };
                var line = (await Preview(a, r)).Items.Single();
                line.Status.ShouldBe("clamped");
                line.ProposedPrice.ShouldBeGreaterThanOrEqualTo(expected);
                if (round == "none") line.ProposedPrice.ShouldBe(expected);
                (await Price(p)).Amount.ShouldBe(160m);
            }
        }
        (await Apply(a, Discount(p))).Clamped.ShouldBe(1);
        (await Price(p)).Amount.ShouldBe(133.34m);
        (await Price(p)).OldAmount.ShouldBe(160m);
        (await (await a.PostAsJsonAsync(Root + "/discount-revert", new BulkDiscountRevertRequest(null, [p.Id], null), Ct)).ReadAsync<BulkDiscountRevertResult>()).Reverted.ShouldBe(1);
        (await Price(p)).Amount.ShouldBe(160m);
        (await Price(p)).OldAmount.ShouldBeNull();
    }

    [Fact]
    public async Task Select_all_must_not_reduce_prices_below_floor()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(120, 100);
        var n = await New(120, null);
        var ok = await New(250, 100);
        var r = Discount(p) with { ProductIds = [p.Id, n.Id, ok.Id], DiscountPercent = 20m, FloorAction = "skip", Rounding = "int" };
        var lines = await Preview(a, r);
        lines.WillApplyTotal.ShouldBe(1);
        lines.WillSkipNoCost.ShouldBe(1);
        lines.WillSkipFloor.ShouldBe(1);
        var forced = r with { CustomPrices = new() { [p.Id] = 96m, [n.Id] = 96m, [ok.Id] = 200m } };
        (await a.PostAsJsonAsync(Root + "/discount-apply", forced, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Price(ok)).Amount.ShouldBe(250m);
        (await Apply(a, r with { MissingCostAction = "apply" })).Updated.ShouldBe(1);
        (await Price(ok)).Amount.ShouldBe(200m);
        (await Price(p)).Amount.ShouldBe(120m);
        (await Price(n)).Amount.ShouldBe(120m);
    }

    [Fact]
    public async Task Reverting_selected_discounts_respects_exclusions_and_expired_legacy_prices()
    {
        using var a = await Staff.AdminAsync(api);
        var active = await New(150, 100, 200);
        var excluded = await New(150, 100, 200);
        var expired = await New(150, 100, 200);
        var past = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3));
        await api.WithDbAsync(db => db.Set<ProductPrice>().Where(x => x.ProductId == expired.Id)
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.SaleUntil, past), Ct));
        var revert = new BulkDiscountRevertRequest(null, [active.Id, excluded.Id, expired.Id], [excluded.Id]);
        var result = await (await a.PostAsJsonAsync(Root + "/discount-revert", revert, Ct)).ReadAsync<BulkDiscountRevertResult>();
        result.Reverted.ShouldBe(1);
        (await Price(active)).Amount.ShouldBe(200m);
        (await Price(excluded)).Amount.ShouldBe(150m);
        (await Price(expired)).Amount.ShouldBe(150m);
    }

    [Fact]
    public async Task No_cost_and_below_threshold_are_skipped_by_default()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(120, 100);
        var n = await New(120, null);
        var ok = await New(250, 100);
        var result = await Apply(a, Discount(p) with { ProductIds = [p.Id, n.Id, ok.Id] });
        result.Updated.ShouldBe(1);
        result.Skipped.ShouldBe(2);
        (await Price(p)).Amount.ShouldBe(120m);
        (await Price(n)).Amount.ShouldBe(120m);
        (await Price(ok)).Amount.ShouldBe(150m);
    }

    [Fact]
    public async Task Discount_must_not_silently_increase_active_price()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(150, 100, 200);
        var r = Discount(p) with { DiscountPercent = 10m };
        var line = (await Preview(a, r)).Items.Single();
        line.Status.ShouldBe("skipped_unchanged");
        line.Warning.ShouldNotBeNull();
        (await Apply(a, r)).Updated.ShouldBe(0);
        (await Price(p)).Amount.ShouldBe(150m);
    }

    [Fact]
    public async Task Repeating_a_discount_can_extend_deadline()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(200, 100);
        var end = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(4));
        var r = Discount(p) with { DiscountPercent = 10m, SaleUntil = end };
        await Apply(a, r);
        var extended = await Apply(a, r with { SaleUntil = end.AddDays(7) });
        extended.Updated.ShouldBe(1);
        await Expire(end.AddDays(1));
        (await Price(p)).Amount.ShouldBe(180m);
        (await Price(p)).SaleUntil.ShouldBe(end.AddDays(7));
    }

    [Fact]
    public async Task Past_deadline_rejected_without_mutation()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(200, 100);
        var r = Discount(p) with
        {
            DiscountPercent = 10m,
            SaleUntil = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)),
            CustomPrices = new() { [p.Id] = 180m }
        };
        foreach (var action in new[] { "discount-preview", "discount-apply" })
            (await a.PostAsJsonAsync(Root + "/" + action, r, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Price(p)).Amount.ShouldBe(200m);
    }

    [Fact]
    public async Task Stale_cost_or_price_or_unconfirmed_scope_aborts_the_whole_batch()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(200, 100);
        var other = await New(200, 100);
        var r = Discount(p) with { ProductIds = [p.Id, other.Id], DiscountPercent = 10m };
        var confirmed = await Confirm(a, r);
        async Task Reject(BulkDiscountRequest request)
        {
            (await a.PostAsJsonAsync(Root + "/discount-apply", request, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await Price(other)).Amount.ShouldBe(200m);
        }
        await Reject(r);
        await Reject(confirmed with { CustomPrices = new() { [p.Id] = 180m } });
        await Reject(confirmed with { CustomPrices = new() { [p.Id] = 1m, [other.Id] = 180m } });
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE accounting.product_last_costs SET price = 140 WHERE product_id = {p.Id}", Ct));
        await Reject(confirmed);
        (await Price(p)).Amount.ShouldBe(200m);
        var refreshed = await Confirm(a, r);
        await api.WithDbAsync(db => db.Set<ProductPrice>().Where(x => x.ProductId == p.Id)
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.Amount, 160m), Ct));
        await Reject(refreshed);
        (await Price(p)).Amount.ShouldBe(160m);
    }

    [Fact]
    public async Task Rounding_must_not_zero_price_or_raise_an_existing_discount_to_the_floor()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(0.5m, null);
        var r = Discount(p) with { FloorMode = "none", Rounding = "int" };
        (await Apply(a, r)).Updated.ShouldBe(0);
        (await Price(p)).Amount.ShouldBe(0.5m);
        var sale = await New(120, 100, 200);
        (await Apply(a, Discount(sale))).Updated.ShouldBe(0);
        (await Price(sale)).Amount.ShouldBe(120m);
    }

    [Fact]
    public async Task Group_subgroup_and_exclusion_and_storefront_rules()
    {
        using var a = await Staff.AdminAsync(api);
        var token = Token();
        var (root, child, leaf) = await CreateGroupsAsync();
        var p = await api.AddProductAsync(root.Slug, token + " parent", 200);
        var sub = await api.AddProductAsync(child.Slug, token + " child", 200);
        var grand = await api.AddProductAsync(leaf.Slug, token + " leaf", 200);
        var hidden = await api.AddProductAsync(leaf.Slug, token + " hidden", 200, visible: false);
        var other = await api.AddProductAsync("ruchnyi-instrument", token + " other", 200);
        var auto = await api.AddProductAsync("ruchnyi-instrument", token + " auto", 150, oldPrice: 200);
        var r = new BulkDiscountRequest([new(root.Id)], null, null, 10m, FloorMode: "none");
        (await Preview(a, r)).TotalMatched.ShouldBe(3);
        (await Preview(a, r with { Categories = [new(child.Id, false)] })).TotalMatched.ShouldBe(1);
        var selected = r with { Categories = [new(child.Id)], ProductIds = [other.Id], ExcludedProductIds = [sub.Id] };
        (await Apply(a, selected)).Updated.ShouldBe(2);
        (await Price(grand)).Amount.ShouldBe(180m);
        (await Price(other)).Amount.ShouldBe(180m);
        (await Price(hidden)).Amount.ShouldBe(200m);
        (await Price(sub)).Amount.ShouldBe(200m);
        (await Price(p)).Amount.ShouldBe(200m);
        var orig = (await a.ReadAsync<PromotionsOverviewDto>(Root)).Settings;
        try
        {
            var rules = new PromotionsSettingsDto("curated_only", false, [new(root.Id)], [other.Id], [sub.Id]);
            await (await a.PutAsJsonAsync(Root, rules, Ct)).ReadAsync<PromotionsSettingsDto>();
            var admin = await a.ReadAsync<PromotionsOverviewDto>(Root + "?search=" + token);
            var sale = await api.CreateClient().ReadAsync<ProductSearchResponse>($"/api/v1/products?q={token}&onSale=true");
            admin.TotalItems.ShouldBe(3);
            admin.Items.Select(i => i.Id).Order().ToArray().ShouldBe(sale.Items.Select(i => i.Id).Order().ToArray());
            sale.Items.Select(i => i.Id).Order().ToArray().ShouldBe(new[] { p.Id, grand.Id, other.Id }.Order().ToArray());
            await (await a.PutAsJsonAsync(Root, rules with { RequireDiscount = true }, Ct)).ReadAsync<PromotionsSettingsDto>();
            var sale2 = await api.CreateClient().ReadAsync<ProductSearchResponse>($"/api/v1/products?onSale=true&q={token}&pageSize=20");
            sale2.Items.Select(i => i.Id).Order().ToArray().ShouldBe(new[] { grand.Id, other.Id }.Order().ToArray());
            await (await a.PutAsJsonAsync(Root, rules with { Mode = "hybrid" }, Ct)).ReadAsync<PromotionsSettingsDto>();
            var sale3 = await api.CreateClient().ReadAsync<ProductSearchResponse>($"/api/v1/products?onSale=true&q={token}&pageSize=21");
            sale3.Items.Select(i => i.Id).Order().ToArray().ShouldBe(new[] { p.Id, grand.Id, other.Id, auto.Id }.Order().ToArray());
            await (await a.PutAsJsonAsync(Root, rules with { Mode = "auto_only", ExcludedProductIds = [auto.Id] }, Ct)).ReadAsync<PromotionsSettingsDto>();
            var automatic = await api.CreateClient().ReadAsync<ProductSearchResponse>($"/api/v1/products?onSale=true&q={token}&pageSize=22");
            automatic.Items.Select(i => i.Id).Order().ToArray().ShouldBe(new[] { grand.Id, other.Id }.Order().ToArray());
        }
        finally { await (await a.PutAsJsonAsync(Root, orig, Ct)).ReadAsync<PromotionsSettingsDto>(); }
    }
    [Fact]
    public async Task Clear_all_should_not_leave_an_unseen_selection()
    {
        using var a = await Staff.AdminAsync(api);
        var sample = await New(200, null);
        var ids = Enumerable.Range(1, 401).Select(i => Guid.NewGuid()).ToArray();
        await api.WithDbAsync(async db =>
        {
            foreach (var id in ids)
            {
                var p = new Product
                {
                    Id = id,
                    Name = "Bulk " + id.ToString("N"),
                    Slug = "test-" + id.ToString("N"),
                    Sku = "T-" + id.ToString("N")[..10],
                    NavkoloId = "nk-" + id.ToString("N"),
                    IsVisible = true,
                    CategoryId = sample.CategoryId,
                    CreatedAt = DateTimeOffset.UtcNow,
                    Price = new ProductPrice { ProductId = id, Amount = 200, UpdatedAt = DateTimeOffset.UtcNow },
                    Stock = new ProductStock { ProductId = id, Quantity = 1, UpdatedAt = DateTimeOffset.UtcNow }
                };
                db.Add(p);
            }
            return await db.SaveChangesAsync(Ct);
        });
        var r = new BulkDiscountRequest(null, ids, null, 10, FloorMode: "none");
        var preview = await Preview(a, r);
        preview.Truncated.ShouldBeFalse();
        preview.Items.Count.ShouldBe(401);
        var exclude = preview.Items.Where(i => i.Status == "apply" || i.Status == "clamped").Select(i => i.ProductId).ToArray();
        var cleared = r with { ExcludedProductIds = exclude, CustomPrices = new() };
        var result = await (await a.PostAsJsonAsync(Root + "/discount-apply", cleared, Ct)).ReadAsync<BulkDiscountApplyResult>();
        result.Updated.ShouldBe(0);
        await api.WithDbAsync(db => db.Set<Product>().Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(Ct));
    }

    [Fact]
    public async Task Future_sale_then_elapsed_keeps_regular_price()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(200, 100);
        var r = Discount(p) with { DiscountPercent = 10m, SaleUntil = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(4)) };
        (await Apply(a, r)).Updated.ShouldBe(1);
        var end = r.SaleUntil!.Value;
        await Expire(end);
        (await Price(p)).Amount.ShouldBe(180m);
        await Expire(end.AddDays(1));
        (await Price(p)).OldAmount.ShouldBeNull();
        (await Price(p)).SaleUntil.ShouldBeNull();
        var shop = await api.CreateClient().ReadAsync<ProductSearchResponse>($"/api/v1/products?q={p.Sku}");
        var row = shop.Items.Single(x => x.Id == p.Id);
        var sale = await api.CreateClient().ReadAsync<ProductSearchResponse>($"/api/v1/products?q={p.Sku}&onSale=true");
        sale.Items.Any(x => x.Id == p.Id).ShouldBeFalse();
        row.Price.ShouldBe(MoneyDto.Hryvnia(200m));
    }

    [Fact]
    public async Task Expiry_never_reprices_legacy_or_manually_edited_products()
    {
        using var a = await Staff.AdminAsync(api);
        var legacy = await New(180, 100, 200);
        var edited = await New(200, 100);
        var newer = await New(200, 100);
        var end = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));
        var r = Discount(edited) with { ProductIds = [edited.Id, newer.Id], DiscountPercent = 10m, SaleUntil = end };
        (await Apply(a, r)).Updated.ShouldBe(2);
        await api.WithDbAsync(db => db.Set<ProductPrice>().Where(x => x.ProductId == legacy.Id)
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.SaleUntil, end), Ct));
        await api.WithDbAsync(db => db.Set<ProductPrice>().Where(x => x.ProductId == edited.Id)
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.Amount, 165m), Ct));
        var later = DateTimeOffset.UtcNow.AddMinutes(2);
        await api.WithDbAsync(db => db.Set<ProductPrice>().Where(x => x.ProductId == newer.Id)
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.UpdatedAt, later), Ct));
        await Expire(end.AddDays(1));
        (await Price(legacy)).Amount.ShouldBe(180m);
        (await Price(edited)).Amount.ShouldBe(165m);
        (await Price(newer)).Amount.ShouldBe(180m);
        (await Expire(end.AddDays(1))).ShouldBe(0);
    }

    [Fact]
    public async Task Smaller_inventory_and_visibility_selection()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(200, 100);
        var outOfStock = await api.AddProductAsync("ruchnyi-instrument", Token(), 200, stock: 0);
        var hidden = await api.AddProductAsync("ruchnyi-instrument", Token(), 200, visible: false);
        var r = new BulkDiscountRequest(null, [p.Id, outOfStock.Id, hidden.Id], null, 10, FloorMode: "none", OnlyInStock: true);
        (await Preview(a, r)).TotalMatched.ShouldBe(1);
        (await Preview(a, r with { OnlyVisible = false })).TotalMatched.ShouldBe(2);
        (await Preview(a, r with { OnlyInStock = false })).TotalMatched.ShouldBe(2);
        (await Preview(a, r with { OnlyVisible = false, OnlyInStock = false })).TotalMatched.ShouldBe(3);
    }

    [Fact]
    public async Task Can_not_apply_invalid_or_empty_percentage()
    {
        using var a = await Staff.AdminAsync(api);
        var p = await New(200, 100);
        foreach (var r in new[] { Discount(p) with { DiscountPercent = 0.01m }, Discount(p) with { FloorPercent = null }, Discount(p) with { FloorMode = "?" }, Discount(p) with { DiscountPercent = 0 }, Discount(p) with { DiscountPercent = 99 }, Discount(p) with { FloorPercent = 100 }, Discount(p) with { ProductIds = [] } })
            (await a.PostAsJsonAsync(Root + "/discount-preview", r, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Price(p)).Amount.ShouldBe(200m);
    }

    [Fact]
    public async Task Base_and_child_selection_does_not_lose_grandchildren()
    {
        using var a = await Staff.AdminAsync(api);
        var (root, sub, leaf) = await CreateGroupsAsync();
        await api.AddProductAsync(leaf.Slug, Token(), 200);
        var r = new BulkDiscountRequest([new(root.Id, true)], null, null, 10, FloorMode: "none");
        var parent = await Preview(a, r);
        var both = await Preview(a, r with { Categories = [new(root.Id, true), new(sub.Id, false)] });
        parent.TotalMatched.ShouldBe(1);
        both.TotalMatched.ShouldBe(1);
    }

    [Fact]
    public async Task Announcement_settings_roundtrip()
    {
        using var a = await Staff.AdminAsync(api);
        const string url = "/api/v1/console/site/home";
        var orig = await a.ReadAsync<HomeSettingsDto>(url);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var item = new HomeAnnouncementDto("Весняна пропозиція", "/sale", true, now.AddDays(-1), now.AddDays(3), "urgent", "Новинка", "До акцій", true);
            var second = item with { Text = "Літні пропозиції", Theme = "season", IsActive = false };
            var settings = orig with { Announcement = item, Announcements = [item, second] };
            var saved = await (await a.PutAsJsonAsync(url, settings, TestJson.Options, Ct)).ReadAsync<HomeSettingsDto>();
            var visible = (await api.CreateClient().ReadAsync<SiteHomeDto>("/api/v1/site/home")).Announcements!.Single();
            saved.Announcements!.Count.ShouldBe(2);
            visible.Theme.ShouldBe("urgent");
            visible.Link.ShouldBe("/sale");
            visible.Badge.ShouldBe(item.Badge);
            visible.ButtonLabel.ShouldBe(item.ButtonLabel);
            visible.Dismissible.ShouldBeTrue();
        }
        finally { await (await a.PutAsJsonAsync(url, orig, TestJson.Options, Ct)).ReadAsync<HomeSettingsDto>(); }
    }
}
