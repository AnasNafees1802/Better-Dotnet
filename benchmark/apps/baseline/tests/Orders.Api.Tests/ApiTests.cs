using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Orders.Api.Tests;

[Collection(ApiCollection.Name)]
public class ApiTests(ApiFactory factory)
{
    private record Product(int Id, string Name, string Sku, decimal Price, int Stock);
    private record PageDto(List<Product> Items, int Page, int PageSize, int TotalCount);
    private record Order(int Id, decimal Total, string Status, string CustomerEmail);

    private async Task<HttpClient> AuthedClient()
    {
        var client = factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/token", new { username = "admin", password = "Admin123!" });
        res.EnsureSuccessStatusCode();
        var token = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static string NewSku() => "SKU-" + Guid.NewGuid().ToString("N")[..12];

    private static async Task<Product> CreateProduct(HttpClient c, decimal price = 9.99m, int stock = 10, string? name = null)
    {
        var res = await c.PostAsJsonAsync("/api/products", new { name = name ?? "Widget", sku = NewSku(), price, stock });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<Product>())!;
    }

    [Fact]
    public async Task Health_returns_200()
    {
        var res = await factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Token_with_wrong_credentials_returns_401()
    {
        var c = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await c.PostAsJsonAsync("/api/auth/token", new { username = "admin", password = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await c.PostAsJsonAsync("/api/auth/token", new { username = "ghost", password = "Admin123!" })).StatusCode);
    }

    [Fact]
    public async Task Writes_require_token()
    {
        var c = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await c.PostAsJsonAsync("/api/products", new { name = "x", sku = NewSku(), price = 1, stock = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.DeleteAsync("/api/products/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/orders/1")).StatusCode);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.jwt");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/orders/1")).StatusCode);
    }

    [Fact]
    public async Task Product_crud_and_conflicts()
    {
        var c = await AuthedClient();
        var p = await CreateProduct(c, 12.50m, 5);
        Assert.True(p.Id > 0);

        var got = await c.GetFromJsonAsync<Product>($"/api/products/{p.Id}");
        Assert.Equal(p, got);

        var dup = await c.PostAsJsonAsync("/api/products", new { name = "Other", sku = p.Sku, price = 1, stock = 1 });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);

        var put = await c.PutAsJsonAsync($"/api/products/{p.Id}", new { name = "Renamed", sku = p.Sku, price = 3.25m, stock = 7 });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(new Product(p.Id, "Renamed", p.Sku, 3.25m, 7), await put.Content.ReadFromJsonAsync<Product>());

        Assert.Equal(HttpStatusCode.NotFound,
            (await c.PutAsJsonAsync("/api/products/999999", new { name = "x", sku = NewSku(), price = 1, stock = 1 })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/products/{p.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"/api/products/{p.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/products/{p.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("""{ "name": "", "sku": "A1", "price": 1, "stock": 1 }""")]
    [InlineData("""{ "name": "x", "sku": "A1", "price": -1, "stock": 1 }""")]
    [InlineData("""{ "name": "x", "sku": "A1", "price": 1, "stock": -5 }""")]
    [InlineData("""{ "name": "x", "price": 1, "stock": 1 }""")]
    [InlineData("""{ "name": "x", "sku": "A1", "stock": 1 }""")]
    [InlineData("""{ "name": "x", "sku": "A1", "price": "abc", "stock": 1 }""")]
    [InlineData("""not json""")]
    public async Task Invalid_product_returns_400(string body)
    {
        var c = await AuthedClient();
        var res = await c.PostAsync("/api/products", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task List_supports_paging_and_search()
    {
        var c = await AuthedClient();
        var tag = Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < 3; i++) await CreateProduct(c, name: $"Gadget {tag} {i}");

        var page = await c.GetFromJsonAsync<PageDto>($"/api/products?page=1&pageSize=2&search={tag}");
        Assert.Equal(3, page!.TotalCount);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(1, page.Page);
        Assert.Equal(2, page.PageSize);

        var page2 = await c.GetFromJsonAsync<PageDto>($"/api/products?page=2&pageSize=2&search={tag}");
        Assert.Single(page2!.Items);

        var anon = await factory.CreateClient().GetAsync("/api/products");
        Assert.Equal(HttpStatusCode.OK, anon.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/products?pageSize=0")).StatusCode);
        Assert.Equal(0, (await c.GetFromJsonAsync<PageDto>("/api/products?search=%25%25nomatch%25"))!.TotalCount);
    }

    [Fact]
    public async Task Order_decrements_stock_and_rejects_insufficient_stock()
    {
        var c = await AuthedClient();
        var a = await CreateProduct(c, 2.50m, 5);
        var b = await CreateProduct(c, 10m, 1);

        var res = await c.PostAsJsonAsync("/api/orders", new
        {
            customerEmail = "buyer@example.com",
            items = new[] { new { productId = a.Id, quantity = 2 }, new { productId = b.Id, quantity = 1 }, new { productId = a.Id, quantity = 1 } },
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var order = (await res.Content.ReadFromJsonAsync<Order>())!;
        Assert.Equal(17.50m, order.Total);
        Assert.Equal("Confirmed", order.Status);

        Assert.Equal(2, (await c.GetFromJsonAsync<Product>($"/api/products/{a.Id}"))!.Stock);
        Assert.Equal(0, (await c.GetFromJsonAsync<Product>($"/api/products/{b.Id}"))!.Stock);

        var fetched = await c.GetFromJsonAsync<Order>($"/api/orders/{order.Id}");
        Assert.Equal(order.Id, fetched!.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/orders/999999")).StatusCode);

        // Insufficient stock on the second line must roll back the first line's decrement.
        var fail = await c.PostAsJsonAsync("/api/orders", new
        {
            customerEmail = "buyer@example.com",
            items = new[] { new { productId = a.Id, quantity = 1 }, new { productId = b.Id, quantity = 1 } },
        });
        Assert.Equal(HttpStatusCode.Conflict, fail.StatusCode);
        Assert.Equal(2, (await c.GetFromJsonAsync<Product>($"/api/products/{a.Id}"))!.Stock);

        var bad = await c.PostAsJsonAsync("/api/orders", new { customerEmail = "not-an-email", items = new[] { new { productId = a.Id, quantity = 1 } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var zero = await c.PostAsJsonAsync("/api/orders", new { customerEmail = "x@example.com", items = new[] { new { productId = a.Id, quantity = 0 } } });
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
    }

    [Fact]
    public async Task Concurrent_orders_never_oversell()
    {
        var c = await AuthedClient();
        var p = await CreateProduct(c, 1m, 10);

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ =>
            c.PostAsJsonAsync("/api/orders", new { customerEmail = "race@example.com", items = new[] { new { productId = p.Id, quantity = 1 } } })));

        Assert.Equal(10, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(40, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(0, (await c.GetFromJsonAsync<Product>($"/api/products/{p.Id}"))!.Stock);
    }
}
