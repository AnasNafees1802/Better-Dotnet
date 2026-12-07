using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Orders.Api.Contracts;
using Orders.Api.Data;

namespace Orders.Api.Controllers;

[ApiController]
[Route("api/orders")]
[Authorize]
public class OrdersController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<OrderResponse>> Create(CreateOrderRequest req, CancellationToken ct)
    {
        // Merge duplicate product lines and lock rows in a stable (ascending id) order to avoid deadlocks.
        var wanted = req.Items!
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => (ProductId: g.Key, Quantity: g.Sum(i => (long)i.Quantity!.Value)))
            .OrderBy(x => x.ProductId)
            .ToList();
        if (wanted.Any(w => w.Quantity > int.MaxValue))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Quantity too large.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        foreach (var (productId, qty) in wanted)
        {
            var q = (int)qty;
            // Atomic conditional decrement: the row lock taken by UPDATE serialises concurrent orders,
            // and the WHERE guard means stock can never go below zero.
            var updated = await db.Products
                .Where(p => p.Id == productId && p.Stock >= q)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - q), ct);
            if (updated == 0)
            {
                var exists = await db.Products.AnyAsync(p => p.Id == productId, ct);
                return exists
                    ? Problem(statusCode: StatusCodes.Status409Conflict, title: $"Insufficient stock for product {productId}.")
                    : Problem(statusCode: StatusCodes.Status400BadRequest, title: $"Product {productId} does not exist.");
            }
        }

        // Rows are locked by this transaction, so these prices are consistent with the stock we reserved.
        var ids = wanted.Select(w => w.ProductId).ToList();
        var prices = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Price, ct);

        var order = new Order
        {
            CustomerEmail = req.CustomerEmail!.Trim(),
            Status = OrderStatus.Confirmed,
            CreatedAt = clock.GetUtcNow(),
            Lines = wanted.Select(w => new OrderLine { ProductId = w.ProductId, Quantity = (int)w.Quantity, UnitPrice = prices[w.ProductId] }).ToList(),
        };
        order.Total = order.Lines.Sum(l => l.UnitPrice * l.Quantity);
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return CreatedAtAction(nameof(Get), new { id = order.Id }, ToResponse(order));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<OrderResponse>> Get(int id, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);
        return order is null ? NotFound() : ToResponse(order);
    }

    private static OrderResponse ToResponse(Order o) => new(
        o.Id, o.CustomerEmail, o.Total, o.Status.ToString(), o.CreatedAt,
        o.Lines.OrderBy(l => l.ProductId).Select(l => new OrderLineResponse(l.ProductId, l.Quantity, l.UnitPrice, l.UnitPrice * l.Quantity)).ToList());
}
