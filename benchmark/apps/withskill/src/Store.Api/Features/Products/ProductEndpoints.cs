using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Store.Api.Data;

namespace Store.Api.Features.Products;

public sealed record ProductDto(int Id, string Name, string Sku, decimal Price, int Stock);

public sealed record ProductRequest(
    [Required, StringLength(200, MinimumLength = 1)] string Name,
    [Required, StringLength(64, MinimumLength = 1), RegularExpression("^[A-Za-z0-9][A-Za-z0-9._-]*$")] string Sku,
    [Required, Range(0.0, 1_000_000_000.0)] decimal? Price,
    [Required, Range(0, int.MaxValue)] int? Stock);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

internal static class ProductEndpoints
{
    public const int MaxPageSize = 100;

    public static void MapProducts(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/products").WithTags("Products");
        g.MapGet("/", List).AllowAnonymous();
        g.MapGet("/{id:int}", Get).AllowAnonymous().WithName("GetProduct");
        g.MapPost("/", Create);
        g.MapPut("/{id:int}", Update);
        g.MapDelete("/{id:int}", Delete);
    }

    private static async Task<Ok<PagedResponse<ProductDto>>> List(
        StoreDbContext db, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null)
    {
        // Clamp rather than reject: page >= 1, 1 <= pageSize <= MaxPageSize.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var query = db.Products.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            // ponytail: ILIKE '%x%' is a seq scan; add a pg_trgm GIN index when the catalog grows.
            var pattern = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(p => EF.Functions.ILike(p.Name, pattern, "\\") || EF.Functions.ILike(p.Sku, pattern, "\\"));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(p => p.Id)
            .Skip((int)Math.Min((long)(page - 1) * pageSize, int.MaxValue))
            .Take(pageSize)
            .Select(p => new ProductDto(p.Id, p.Name, p.Sku, p.Price, p.Stock))
            .ToListAsync(ct);

        return TypedResults.Ok(new PagedResponse<ProductDto>(items, page, pageSize, total));
    }

    private static async Task<Results<Ok<ProductDto>, NotFound>> Get(int id, StoreDbContext db, CancellationToken ct) =>
        await db.Products.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new ProductDto(p.Id, p.Name, p.Sku, p.Price, p.Stock))
            .FirstOrDefaultAsync(ct) is { } dto
            ? TypedResults.Ok(dto)
            : TypedResults.NotFound();

    private static async Task<Results<CreatedAtRoute<ProductDto>, ProblemHttpResult>> Create(
        ProductRequest req, StoreDbContext db, CancellationToken ct)
    {
        var product = new Product { Name = req.Name.Trim(), Sku = req.Sku, Price = req.Price!.Value, Stock = req.Stock!.Value };
        db.Products.Add(product);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return DuplicateSku(req.Sku);
        }

        return TypedResults.CreatedAtRoute(ToDto(product), "GetProduct", new { id = product.Id });
    }

    private static async Task<Results<Ok<ProductDto>, NotFound, ProblemHttpResult>> Update(
        int id, ProductRequest req, StoreDbContext db, CancellationToken ct)
    {
        int affected;
        try
        {
            affected = await db.Products.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Name, req.Name.Trim())
                .SetProperty(p => p.Sku, req.Sku)
                .SetProperty(p => p.Price, req.Price!.Value)
                .SetProperty(p => p.Stock, req.Stock!.Value), ct);
        }
        catch (Exception ex) when (ex.IsUniqueViolation())
        {
            return DuplicateSku(req.Sku);
        }

        return affected == 0
            ? TypedResults.NotFound()
            : TypedResults.Ok(new ProductDto(id, req.Name.Trim(), req.Sku, req.Price!.Value, req.Stock!.Value));
    }

    private static async Task<Results<NoContent, NotFound>> Delete(int id, StoreDbContext db, CancellationToken ct) =>
        await db.Products.Where(p => p.Id == id).ExecuteDeleteAsync(ct) == 0
            ? TypedResults.NotFound()
            : TypedResults.NoContent();

    private static ProductDto ToDto(Product p) => new(p.Id, p.Name, p.Sku, p.Price, p.Stock);

    private static ProblemHttpResult DuplicateSku(string sku) =>
        TypedResults.Problem($"A product with SKU '{sku}' already exists.", statusCode: StatusCodes.Status409Conflict, title: "Duplicate SKU");

    private static string EscapeLike(string s) => s.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
