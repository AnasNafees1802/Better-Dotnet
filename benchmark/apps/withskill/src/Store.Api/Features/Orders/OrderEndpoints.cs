using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Store.Api.Data;

namespace Store.Api.Features.Orders;

public sealed record OrderItemRequest([Range(1, int.MaxValue)] int ProductId, [Range(1, 10_000)] int Quantity);

public sealed record PlaceOrderRequest(
    [Required, EmailAddress, MaxLength(254)] string CustomerEmail,
    [Required, MinLength(1), MaxLength(100)] List<OrderItemRequest> Items);

public sealed record OrderLineDto(int? ProductId, string ProductName, string Sku, decimal UnitPrice, int Quantity, decimal LineTotal);

public sealed record OrderDto(int Id, string CustomerEmail, decimal Total, OrderStatus Status, DateTimeOffset CreatedAt, IReadOnlyList<OrderLineDto> Items);

internal static partial class OrderEndpoints
{
    public static void MapOrders(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/orders").WithTags("Orders"); // protected by the fallback policy
        g.MapPost("/", Place);
        g.MapGet("/{id:int}", Get).WithName("GetOrder");
    }

    private static async Task<Results<Ok<OrderDto>, NotFound>> Get(int id, StoreDbContext db, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => new OrderDto(o.Id, o.CustomerEmail, o.Total, o.Status, o.CreatedAt,
                o.Lines.OrderBy(l => l.Id)
                    .Select(l => new OrderLineDto(l.ProductId, l.ProductName, l.Sku, l.UnitPrice, l.Quantity, l.UnitPrice * l.Quantity))
                    .ToList()))
            .FirstOrDefaultAsync(ct) is { } dto
            ? TypedResults.Ok(dto)
            : TypedResults.NotFound();

    private static async Task<Results<CreatedAtRoute<OrderDto>, ProblemHttpResult>> Place(
        PlaceOrderRequest req, StoreDbContext db, TimeProvider clock, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var log = loggerFactory.CreateLogger("Store.Orders");

        // Merge duplicate products and lock rows in ascending id order so concurrent orders cannot deadlock.
        var lines = req.Items
            .GroupBy(i => i.ProductId)
            .Select(g => (ProductId: g.Key, Quantity: g.Sum(i => i.Quantity)))
            .OrderBy(l => l.ProductId)
            .ToList();
        var ids = lines.Select(l => l.ProductId).ToList();

        // Retry-on-failure requires user transactions to run inside the execution strategy; the delegate is re-entrant.
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            foreach (var (productId, quantity) in lines)
            {
                // Atomic conditional decrement: never oversells, no read-modify-write race.
                var affected = await db.Products
                    .Where(p => p.Id == productId && p.Stock >= quantity)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - quantity), ct);
                if (affected == 0)
                {
                    await tx.RollbackAsync(ct);
                    if (!await db.Products.AnyAsync(p => p.Id == productId, ct))
                    {
                        return (Results<CreatedAtRoute<OrderDto>, ProblemHttpResult>)TypedResults.Problem(
                            $"Product {productId} does not exist.", statusCode: StatusCodes.Status400BadRequest, title: "Unknown product");
                    }

                    log.InsufficientStock(productId, quantity);
                    return TypedResults.Problem(
                        $"Insufficient stock for product {productId}.", statusCode: StatusCodes.Status409Conflict, title: "Insufficient stock");
                }
            }

            // Rows are locked by our updates, so these prices are consistent with the stock we reserved.
            var products = await db.Products.AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.Name, p.Sku, p.Price })
                .ToDictionaryAsync(p => p.Id, ct);

            var order = new Order
            {
                CustomerEmail = req.CustomerEmail.Trim(),
                Status = OrderStatus.Placed,
                CreatedAt = clock.GetUtcNow(),
                Lines = lines.Select(l => new OrderLine
                {
                    ProductId = l.ProductId,
                    ProductName = products[l.ProductId].Name,
                    Sku = products[l.ProductId].Sku,
                    UnitPrice = products[l.ProductId].Price,
                    Quantity = l.Quantity,
                }).ToList(),
            };
            order.Total = order.Lines.Sum(l => l.UnitPrice * l.Quantity);

            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            log.OrderPlaced(order.Id, order.Total);
            return TypedResults.CreatedAtRoute(ToDto(order), "GetOrder", new { id = order.Id });
        });
    }

    private static OrderDto ToDto(Order o) => new(o.Id, o.CustomerEmail, o.Total, o.Status, o.CreatedAt,
        o.Lines.Select(l => new OrderLineDto(l.ProductId, l.ProductName, l.Sku, l.UnitPrice, l.Quantity, l.UnitPrice * l.Quantity)).ToList());

    [LoggerMessage(Level = LogLevel.Information, Message = "Order {OrderId} placed, total {Total}")]
    private static partial void OrderPlaced(this ILogger logger, int orderId, decimal total);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Insufficient stock for product {ProductId}, requested {Quantity}")]
    private static partial void InsufficientStock(this ILogger logger, int productId, int quantity);
}
