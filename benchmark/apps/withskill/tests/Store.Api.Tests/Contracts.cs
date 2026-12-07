namespace Store.Api.Tests;

public sealed record ProductBody(int Id, string Name, string Sku, decimal Price, int Stock);

public sealed record PageBody(List<ProductBody> Items, int Page, int PageSize, int TotalCount);

public sealed record OrderBody(int Id, string CustomerEmail, decimal Total, string Status);

internal static class Sku
{
    public static string New() => $"T-{Guid.NewGuid():N}"[..20];
}
