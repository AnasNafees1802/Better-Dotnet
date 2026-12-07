using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Orders.Api.Contracts;
using Orders.Api.Data;

namespace Orders.Api.Controllers;

[ApiController]
[Route("api/products")]
public class ProductsController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public async Task<PagedResponse<ProductResponse>> List([FromQuery] ProductQuery q, CancellationToken ct)
    {
        var query = db.Products.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var pattern = $"%{EscapeLike(q.Search.Trim())}%";
            query = query.Where(p => EF.Functions.ILike(p.Name, pattern, "\\") || EF.Functions.ILike(p.Sku, pattern, "\\"));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(p => p.Id)
            .Skip((int)Math.Min((long)(q.Page - 1) * q.PageSize, int.MaxValue))
            .Take(q.PageSize)
            .Select(p => new ProductResponse(p.Id, p.Name, p.Sku, p.Price, p.Stock))
            .ToListAsync(ct);
        return new PagedResponse<ProductResponse>(items, q.Page, q.PageSize, total);
    }

    [HttpGet("{id:int}")]
    [AllowAnonymous]
    public async Task<ActionResult<ProductResponse>> Get(int id, CancellationToken ct)
    {
        var p = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        return p is null ? NotFound() : ToResponse(p);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ProductResponse>> Create(ProductRequest req, CancellationToken ct)
    {
        var p = new Product { Name = req.Name!.Trim(), Sku = req.Sku!, Price = decimal.Round(req.Price!.Value, 2), Stock = req.Stock!.Value };
        db.Products.Add(p);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation()) { return SkuConflict(req.Sku!); }
        return CreatedAtAction(nameof(Get), new { id = p.Id }, ToResponse(p));
    }

    [HttpPut("{id:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ProductResponse>> Update(int id, ProductRequest req, CancellationToken ct)
    {
        var p = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p is null) return NotFound();
        p.Name = req.Name!.Trim();
        p.Sku = req.Sku!;
        p.Price = decimal.Round(req.Price!.Value, 2);
        p.Stock = req.Stock!.Value;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation()) { return SkuConflict(req.Sku!); }
        return ToResponse(p);
    }

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        try
        {
            var deleted = await db.Products.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
            return deleted == 0 ? NotFound() : NoContent();
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Product is referenced by existing orders and cannot be deleted.");
        }
    }

    private ObjectResult SkuConflict(string sku) =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: $"A product with SKU '{sku}' already exists.");

    private static ProductResponse ToResponse(Product p) => new(p.Id, p.Name, p.Sku, p.Price, p.Stock);

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
