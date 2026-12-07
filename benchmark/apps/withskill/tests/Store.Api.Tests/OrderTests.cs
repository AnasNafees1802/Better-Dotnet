using System.Net;
using System.Net.Http.Json;

namespace Store.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class OrderTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ProductBody> CreateProduct(HttpClient client, int stock, decimal price = 10m)
    {
        var res = await client.PostAsJsonAsync("/api/products", new { name = "Orderable", sku = Sku.New(), price, stock }, Ct);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<ProductBody>(Ct))!;
    }

    private static Task<HttpResponseMessage> PlaceOrder(HttpClient client, params (int ProductId, int Quantity)[] items) =>
        client.PostAsJsonAsync("/api/orders", new
        {
            customerEmail = "buyer@example.com",
            items = items.Select(i => new { productId = i.ProductId, quantity = i.Quantity }),
        }, Ct);

    [Fact]
    public async Task Place_order_computes_total_and_decrements_stock()
    {
        using var client = factory.CreateAuthedClient();
        var a = await CreateProduct(client, stock: 10, price: 2.50m);
        var b = await CreateProduct(client, stock: 5, price: 4m);

        var res = await PlaceOrder(client, (a.Id, 2), (b.Id, 1), (a.Id, 1));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var order = (await res.Content.ReadFromJsonAsync<OrderBody>(Ct))!;
        Assert.Equal(11.50m, order.Total);
        Assert.Equal("Placed", order.Status);

        Assert.Equal(7, (await client.GetFromJsonAsync<ProductBody>($"/api/products/{a.Id}", Ct))!.Stock);
        Assert.Equal(4, (await client.GetFromJsonAsync<ProductBody>($"/api/products/{b.Id}", Ct))!.Stock);

        var fetched = await client.GetFromJsonAsync<OrderBody>($"/api/orders/{order.Id}", Ct);
        Assert.Equal(order, fetched);
    }

    [Fact]
    public async Task Insufficient_stock_returns_409_and_rolls_back_all_lines()
    {
        using var client = factory.CreateAuthedClient();
        var a = await CreateProduct(client, stock: 10);
        var b = await CreateProduct(client, stock: 1);

        var res = await PlaceOrder(client, (a.Id, 3), (b.Id, 2));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal(10, (await client.GetFromJsonAsync<ProductBody>($"/api/products/{a.Id}", Ct))!.Stock);
    }

    [Fact]
    public async Task Invalid_orders_are_rejected()
    {
        using var client = factory.CreateAuthedClient();
        var a = await CreateProduct(client, stock: 10);

        Assert.Equal(HttpStatusCode.BadRequest, (await PlaceOrder(client, (999_999, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PlaceOrder(client, (a.Id, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PlaceOrder(client)).StatusCode);
        var badEmail = await client.PostAsJsonAsync("/api/orders", new { customerEmail = "nope", items = new[] { new { productId = a.Id, quantity = 1 } } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);
    }

    [Fact]
    public async Task Orders_require_token_and_unknown_id_is_404()
    {
        using var anon = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await PlaceOrder(anon, (1, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/orders/1", Ct)).StatusCode);

        using var client = factory.CreateAuthedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/orders/999999", Ct)).StatusCode);
    }

    [Fact]
    public async Task Parallel_orders_never_oversell()
    {
        using var client = factory.CreateAuthedClient();
        var product = await CreateProduct(client, stock: 10);

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => PlaceOrder(client, (product.Id, 1))));

        Assert.Equal(10, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(0, (await client.GetFromJsonAsync<ProductBody>($"/api/products/{product.Id}", Ct))!.Stock);
    }
}
