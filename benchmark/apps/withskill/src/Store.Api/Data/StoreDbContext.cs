using Microsoft.EntityFrameworkCore;

namespace Store.Api.Data;

public sealed class StoreDbContext(DbContextOptions<StoreDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(b =>
        {
            b.Property(p => p.Name).HasMaxLength(200);
            b.Property(p => p.Sku).HasMaxLength(64);
            b.HasIndex(p => p.Sku).IsUnique();
            b.Property(p => p.Price).HasPrecision(18, 2);
            b.ToTable(t =>
            {
                t.HasCheckConstraint("ck_products_stock_nonneg", "stock >= 0");
                t.HasCheckConstraint("ck_products_price_nonneg", "price >= 0");
            });
        });

        modelBuilder.Entity<Order>(b =>
        {
            b.Property(o => o.CustomerEmail).HasMaxLength(254);
            b.Property(o => o.Total).HasPrecision(18, 2);
            b.Property(o => o.Status).HasConversion<string>().HasMaxLength(32);
            b.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrderLine>(b =>
        {
            b.Property(l => l.ProductName).HasMaxLength(200);
            b.Property(l => l.Sku).HasMaxLength(64);
            b.Property(l => l.UnitPrice).HasPrecision(18, 2);
            b.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.SetNull);
            b.ToTable(t => t.HasCheckConstraint("ck_order_lines_quantity_pos", "quantity > 0"));
        });

        modelBuilder.Entity<User>(b =>
        {
            b.Property(u => u.Username).HasMaxLength(100);
            b.Property(u => u.PasswordHash).HasMaxLength(500);
            b.HasIndex(u => u.Username).IsUnique();
        });
    }
}
