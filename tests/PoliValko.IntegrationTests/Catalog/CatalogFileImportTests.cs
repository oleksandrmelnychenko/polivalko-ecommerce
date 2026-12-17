using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PoliValko.Catalog.Contracts;
using PoliValko.Catalog.Domain;
using PoliValko.Navkolo.Contracts;

namespace PoliValko.IntegrationTests;

public sealed class CatalogFileImportTests(ApiFactory api)
{
    private const string Base = "/api/v1/console/integration/navkolo/import";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> Send(HttpClient client, string csv, CatalogFileOptions options, string? token = null)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(csv, Encoding.UTF8, "text/csv"), "file", "catalog.csv");
        form.Add(new StringContent(JsonSerializer.Serialize(options, JsonSerializerOptions.Web)), "options");
        if (token != null) form.Add(new StringContent(token), "token");
        return await client.PostAsync(Base + (token == null ? "/preview" : "/confirm"), form, Ct);
    }

    private Task<Product> Read(Guid id) => api.WithDbAsync(db => db.Set<Product>().Include(p => p.Stock)
        .Include(p => p.Price).Include(p => p.Attributes).SingleAsync(p => p.Id == id, Ct));

    [Fact]
    public async Task Preview_is_read_only_confirm_is_bound_to_fields_and_snapshot_and_replay_is_safe()
    {
        var admin = await Staff.AdminAsync(api);
        var product = await api.AddProductAsync("vse-dlia-polyvu", "Стара", 125, 10, 200);
        var csv = $"navkolo_id;name;price;stock;barcode\n{product.NavkoloId};Нова;70;;4006381333931";
        var options = new CatalogFileOptions(["name", "barcode", "stock", "oldPrice"]);
        var preview = await (await Send(admin, csv, options)).ReadAsync<CatalogFilePreview>();
        preview.Updated.ShouldBe(1);
        var token = preview.Token.ShouldNotBeNull();
        (await Read(product.Id)).Name.ShouldBe("Стара");
        (await Send(admin, csv, new(["name", "price"]), token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Send(admin, csv.Replace("Нова", "Інша", StringComparison.Ordinal), options, token))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(product.Id)).Name.ShouldBe("Стара");
        await (await Send(admin, csv, options, token)).ReadAsync<ImportRunDto>();
        var after = await Read(product.Id);
        after.Name.ShouldBe("Нова");
        after.Stock.Quantity.ShouldBe(10);
        after.Price.Amount.ShouldBe(125);
        after.Price.OldAmount.ShouldBe(200);
        after.Attributes.ShouldHaveSingleItem().Value.ShouldBe("4006381333931");
        (await Send(admin, csv, options, token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await (await Send(admin, csv, options)).ReadAsync<CatalogFilePreview>()).Unchanged.ShouldBe(1);

        var change = $"navkolo_id;stock\n{product.NavkoloId};2";
        var next = await (await Send(admin, change, options)).ReadAsync<CatalogFilePreview>();
        await api.WithDbAsync(db => db.Set<ProductStock>().Where(p => p.ProductId == product.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedQuantity, 3m), Ct));
        (await Send(admin, change, options, next.Token.ShouldNotBeNull())).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(product.Id)).Stock.Quantity.ShouldBe(10);
    }

    [Fact]
    public async Task Matching_aliases_are_one_barcode_and_a_replacement_updates_both_but_distinct_values_are_protected()
    {
        var admin = await Staff.AdminAsync(api);
        var item = await api.AddProductAsync("vse-dlia-polyvu", "Дві характеристики", 15);
        await api.WithDbAsync(async db =>
        {
            foreach (var name in new[] { "Штрихкод", "EAN" })
                db.Add(new ProductAttribute { Id = Guid.NewGuid(), ProductId = item.Id, Name = name, Value = "QA-BAR-A" });
            return await db.SaveChangesAsync(Ct);
        });
        var options = new CatalogFileOptions(["barcode"]);
        var head = $"navkolo_id;barcode\n{item.NavkoloId};";
        (await (await Send(admin, head + "QA-BAR-A", options)).ReadAsync<CatalogFilePreview>()).Unchanged.ShouldBe(1);
        var plan = await (await Send(admin, head + "QA-BAR-B", options)).ReadAsync<CatalogFilePreview>();
        plan.Updated.ShouldBe(1);
        await (await Send(admin, head + "QA-BAR-B", options, plan.Token.ShouldNotBeNull())).ReadAsync<ImportRunDto>();
        var after = await Read(item.Id);
        after.Attributes.Count.ShouldBe(2);
        after.Attributes.ShouldAllBe(a => a.Value == "QA-BAR-B");
        await api.WithDbAsync(db => db.Set<ProductAttribute>().Where(a => a.ProductId == item.Id && a.Name == "EAN")
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Value, "QA-BAR-C"), Ct));
        var ambiguous = await (await Send(admin, head + "QA-BAR-D", options)).ReadAsync<CatalogFilePreview>();
        ambiguous.Errors.ShouldBe(1);
        ambiguous.Token.ShouldBeNull();
    }

    [Fact]
    public async Task Draft_fixes_are_revalidated_skipped_rows_cannot_write_and_changes_invalidate_the_preview()
    {
        var admin = await Staff.AdminAsync(api);
        var a = await api.AddProductAsync("vse-dlia-polyvu", "Картка А", 15);
        var b = await api.AddProductAsync("vse-dlia-polyvu", "Картка Б", 21);
        var csv = $"navkolo_id;price;name\n{a.NavkoloId};помилка;А\n{b.NavkoloId};-1;Б";
        var options = new CatalogFileOptions(["name", "price"]);
        var invalid = await (await Send(admin, csv, options)).ReadAsync<CatalogFilePreview>();
        invalid.Errors.ShouldBe(2);
        invalid.Rows[0].Problems.ShouldNotBeNull().ContainsKey("price").ShouldBeTrue();
        invalid.Token.ShouldBeNull();
        CatalogFileOptions Fix(string price) => options with { Corrections = new()
        {
            [2] = new(false, new() { ["price"] = price }),
            [3] = new(true),
        } };
        (await (await Send(admin, csv, Fix("-5"))).ReadAsync<CatalogFilePreview>()).Errors.ShouldBe(1);
        var plan = await (await Send(admin, csv, Fix("28,50"))).ReadAsync<CatalogFilePreview>();
        plan.Errors.ShouldBe(0);
        plan.Updated.ShouldBe(1);
        plan.Rows[1].Action.ShouldBe("skipped");
        var token = plan.Token.ShouldNotBeNull();
        (await Send(admin, csv, Fix("50"), token)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(a.Id)).Price.Amount.ShouldBe(15);
        await (await Send(admin, csv, Fix("28,50"), token)).ReadAsync<ImportRunDto>();
        (await Read(a.Id)).Price.Amount.ShouldBe(28.5m);
        (await Read(b.Id)).Name.ShouldBe("Картка Б");
        (await Read(b.Id)).Price.Amount.ShouldBe(21);
    }

    [Fact]
    public async Task Warehouse_price_and_stock_are_preserved_and_existing_shared_skus_do_not_block_an_exact_match()
    {
        var admin = await Staff.AdminAsync(api);
        var a = await api.AddProductAsync("vse-dlia-polyvu", "Один", 121, 8, 250);
        var b = await api.AddProductAsync("vse-dlia-polyvu", "Інший", 100);
        var wh = Guid.NewGuid();
        var org = Guid.NewGuid();
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.references(id,source_account,source_id,kind,title) VALUES
                ({org},'test',{org.ToString()},'organization','Тест імпорту'), ({wh},'test',{wh.ToString()},'store','Склад імпорту');
            INSERT INTO accounting.warehouse_stock(org_id,store_id,product_id,quantity) VALUES ({org},{wh},{a.Id},8);
            UPDATE catalog.product_stock SET warehouse_org_id={org},warehouse_store_id={wh} WHERE product_id={a.Id};
            UPDATE catalog.products SET sku={a.Sku} WHERE id={b.Id};
            """, Ct));
        var settings = new CatalogFileOptions(["sku", "name", "price", "oldPrice", "stock"]);
        var csv = $"navkolo_id;sku;name;price;old_price;stock\n{a.NavkoloId};{a.Sku};Змінено;1;2;0";
        var plan = await (await Send(admin, csv, settings)).ReadAsync<CatalogFilePreview>();
        plan.Rows.Single().Details.ShouldContain(m => m.Contains("складі", StringComparison.Ordinal));
        await (await Send(admin, csv, settings, plan.Token.ShouldNotBeNull())).ReadAsync<ImportRunDto>();
        var after = await Read(a.Id);
        after.Name.ShouldBe("Змінено");
        after.Price.Amount.ShouldBe(121);
        after.Price.OldAmount.ShouldBe(250);
        after.Stock.Quantity.ShouldBe(8);
        (await Read(b.Id)).Name.ShouldBe("Інший");
    }

    [Fact]
    public async Task Duplicate_codes_barcodes_and_precision_errors_block_entire_batch()
    {
        var admin = await Staff.AdminAsync(api);
        var a = await api.AddProductAsync("vse-dlia-polyvu", "Товар A", 125);
        var b = await api.AddProductAsync("vse-dlia-polyvu", "Товар Б", 80);
        var csv = $"""
            navkolo_id;name;barcode;price
            {a.NavkoloId};Зміна;036000291452;65
            {b.NavkoloId};Інша;0036000291452;75
            {a.NavkoloId};Повтор;;12
            q-{a.Id};Помилка;;0.001
            """;
        var settings = new CatalogFileOptions(["barcode", "name", "price"]);
        var preview = await (await Send(admin, csv, settings)).ReadAsync<CatalogFilePreview>();
        preview.Errors.ShouldBe(3);
        preview.Token.ShouldBeNull();
        (await Send(admin, csv, settings, "invalid")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(a.Id)).Name.ShouldBe("Товар A");
        (await Read(a.Id)).Attributes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Creation_and_document_link_are_atomic_and_repeated_file_does_not_duplicate()
    {
        var admin = await Staff.AdminAsync(api);
        var partner = Guid.NewGuid();
        var code = $"test-{partner:N}";
        await api.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounting.partners(id, source_account, source_id, title, details)
            VALUES ({partner},'test',{code},'Тест імпорту',jsonb_build_object('category',jsonb_build_object('title','Постачальники')))
            """, Ct));
        (await admin.ReadAsync<List<CatalogFilePartner>>(Base + "/suppliers")).ShouldContain(p => p.Id == partner);
        var csv = $"navkolo_id;code;name;group;price;stock\ndntrade-code:{code};{code};Граблі;Ручний інструмент;45,60;3";
        var supplier = new CatalogFileSupplier(partner, new DateOnly(2025, 1, 2), "НК-42");
        var settings = new CatalogFileOptions([], true, supplier);
        var preview = await (await Send(admin, csv, settings)).ReadAsync<CatalogFilePreview>();
        preview.Created.ShouldBe(1);
        preview.Linked.ShouldBe(1);
        Task<int> Count() => api.WithDbAsync(db => db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM accounting.product_supplier_links l
            JOIN catalog.products p ON p.id=l.product_id WHERE l.partner_id={partner} AND p.source_code={code}
              AND l.document_reference='НК-42' AND l.effective_day={supplier.Day}
            """).SingleAsync(Ct));
        (await Count()).ShouldBe(0);
        await (await Send(admin, csv, settings, preview.Token.ShouldNotBeNull())).ReadAsync<ImportRunDto>();
        (await Count()).ShouldBe(1);
        var repeat = await (await Send(admin, $"code\n{code}", settings)).ReadAsync<CatalogFilePreview>();
        repeat.Token.ShouldBeNull();
        repeat.Linked.ShouldBe(0);
        var conflict = settings with { Supplier = supplier with { Document = "НК-43" } };
        (await (await Send(admin, csv, conflict)).ReadAsync<CatalogFilePreview>()).Errors.ShouldBe(1);
        (await Count()).ShouldBe(1);
    }
}
