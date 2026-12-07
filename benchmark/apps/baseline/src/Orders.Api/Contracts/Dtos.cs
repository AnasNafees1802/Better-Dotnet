using System.ComponentModel.DataAnnotations;

namespace Orders.Api.Contracts;

public record TokenRequest(
    [Required, StringLength(100)] string? Username,
    [Required, StringLength(200)] string? Password);

public record TokenResponse(string AccessToken);

public record ProductRequest(
    [Required, StringLength(200, MinimumLength = 1)] string? Name,
    [Required, StringLength(64, MinimumLength = 1), RegularExpression(@"^[A-Za-z0-9][A-Za-z0-9._-]*$")] string? Sku,
    [Required, Range(typeof(decimal), "0", "1000000000", ParseLimitsInInvariantCulture = true)] decimal? Price,
    [Required, Range(0, int.MaxValue)] int? Stock);

public record ProductResponse(int Id, string Name, string Sku, decimal Price, int Stock);

public class ProductQuery
{
    [Range(1, int.MaxValue)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 20;
    [StringLength(200)] public string? Search { get; init; }
}

public record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public record OrderItemRequest(
    [Required, Range(1, int.MaxValue)] int? ProductId,
    [Required, Range(1, 10_000)] int? Quantity);

public record CreateOrderRequest(
    [Required, EmailAddress, StringLength(320)] string? CustomerEmail,
    [Required, MinLength(1), MaxLength(100)] List<OrderItemRequest>? Items);

public record OrderLineResponse(int ProductId, int Quantity, decimal UnitPrice, decimal LineTotal);

public record OrderResponse(
    int Id, string CustomerEmail, decimal Total, string Status, DateTimeOffset CreatedAt, IReadOnlyList<OrderLineResponse> Items);
