using System.Net;
using System.Net.Http.Json;

namespace Store.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class ProductTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ProductBody> Create(HttpClient client, string? sku = null, int stock = 5, decimal price = 9.99m, string name = "Widget")
    {
        var res = await client.PostAsJsonAsync("/api/products", new { name, sku = sku ?? Sku.New(), price, stock }, Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.NotNull(res.Headers.Location);
        return (await res.Content.ReadFromJsonAsync<ProductBody>(Ct))!;
    }

    [Fact]
    public async Task Create_then_get_round_trips()
    {
        using var client = factory.CreateAuthedClient();
        var created = await Create(client, price: 12.50m, stock: 3);
        Assert.True(created.Id > 0);

        using var anon = factory.CreateClient();
        var fetched = await anon.GetFromJsonAsync<ProductBody>($"/api/products/{created.Id}", Ct);
        Assert.Equal(created, fetched);
    }

    [Fact]
    public async Task Create_requires_token()
    {
        using var anon = factory.CreateClient();
        var res = await anon.PostAsJsonAsync("/api/products", new { name = "x", sku = Sku.New(), price = 1, stock = 1 }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    public static TheoryData<object> InvalidBodies => new()
    {
        new { name = "", sku = "OK-1", price = 1, stock = 1 },
        new { name = "x", sku = "", price = 1, stock = 1 },
        new { name = "x", sku = "OK-2", price = -1, stock = 1 },
        new { name = "x", sku = "OK-3", price = 1, stock = -1 },
        new { name = "x", sku = "OK-4", stock = 1 },
        new { name = new string('a', 201), sku = "OK-5", price = 1, stock = 1 },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Invalid_input_returns_400(object body)
    {
        using var client = factory.CreateAuthedClient();
        var res = await client.PostAsJsonAsync("/api/products", body, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Duplicate_sku_returns_409_on_create_and_update()
    {
        using var client = factory.CreateAuthedClient();
        var a = await Create(client);
        var b = await Create(client);

        var dup = await client.PostAsJsonAsync("/api/products", new { name = "y", sku = a.Sku, price = 1, stock = 1 }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);

        var upd = await client.PutAsJsonAsync($"/api/products/{b.Id}", new { name = "y", sku = a.Sku, price = 1, stock = 1 }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, upd.StatusCode);
    }

    [Fact]
    public async Task Update_and_delete()
    {
        using var client = factory.CreateAuthedClient();
        var p = await Create(client);

        var upd = await client.PutAsJsonAsync($"/api/products/{p.Id}", new { name = "Renamed", sku = p.Sku, price = 2.5m, stock = 7 }, Ct);
        Assert.Equal(HttpStatusCode.OK, upd.StatusCode);
        Assert.Equal(new ProductBody(p.Id, "Renamed", p.Sku, 2.5m, 7), await upd.Content.ReadFromJsonAsync<ProductBody>(Ct));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/products/{p.Id}", new { name = "", sku = p.Sku, price = 1, stock = 1 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("/api/products/999999", new { name = "a", sku = Sku.New(), price = 1, stock = 1 }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/products/{p.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/products/{p.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/products/{p.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task List_paginates_searches_and_caps_page_size()
    {
        using var client = factory.CreateAuthedClient();
        var tag = Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < 3; i++)
        {
            await Create(client, name: $"Gadget {tag} {i}");
        }

        await Create(client, name: "100% literal_match"); // wildcard chars must be matched literally

        var page = await client.GetFromJsonAsync<PageBody>($"/api/products?page=2&pageSize=2&search={tag}", Ct);
        Assert.Equal(3, page!.TotalCount);
        Assert.Equal(2, page.Page);
        Assert.Single(page.Items);

        var capped = await client.GetFromJsonAsync<PageBody>("/api/products?pageSize=100000", Ct);
        Assert.Equal(100, capped!.PageSize);

        var wildcard = await client.GetFromJsonAsync<PageBody>("/api/products?search=%25", Ct);
        Assert.All(wildcard!.Items, p => Assert.Contains("%", p.Name, StringComparison.Ordinal));
    }
}
