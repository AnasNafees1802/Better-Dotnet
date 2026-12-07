using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Store.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AuthTests(ApiFactory factory)
{
    [Fact]
    public void Valid_credentials_issue_a_token() => Assert.False(string.IsNullOrEmpty(factory.AccessToken));

    [Theory]
    [InlineData("admin", "wrong-password")]
    [InlineData("nobody", "Admin123!")]
    public async Task Wrong_credentials_return_401(string username, string password)
    {
        using var client = factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/token", new { username, password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Tampered_token_is_rejected()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.AccessToken![..^4] + "AAAA");
        var res = await client.PostAsJsonAsync("/api/products", new { name = "x", sku = Sku.New(), price = 1, stock = 1 }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Health_returns_200()
    {
        using var client = factory.CreateClient();
        var res = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
}
