using Microsoft.EntityFrameworkCore;

namespace Orders.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Product>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(200);
            e.Property(p => p.Sku).HasMaxLength(64);
            e.Property(p => p.Price).HasPrecision(18, 2);
            e.HasIndex(p => p.Sku).IsUnique();
            e.ToTable(t =>
            {
                // Last line of defence against overselling, independent of app code.
                t.HasCheckConstraint("CK_Products_Stock_NonNegative", "\"Stock\" >= 0");
                t.HasCheckConstraint("CK_Products_Price_NonNegative", "\"Price\" >= 0");
            });
        });

        b.Entity<Order>(e =>
        {
            e.Property(o => o.CustomerEmail).HasMaxLength(320);
            e.Property(o => o.Total).HasPrecision(18, 2);
            e.Property(o => o.Status).HasConversion<string>().HasMaxLength(32);
            e.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OrderLine>(e =>
        {
            e.Property(l => l.UnitPrice).HasPrecision(18, 2);
            // Restrict: a product referenced by orders cannot be hard-deleted (keeps order history intact).
            e.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<User>(e =>
        {
            e.Property(u => u.Username).HasMaxLength(100);
            e.Property(u => u.Role).HasMaxLength(50);
            e.HasIndex(u => u.Username).IsUnique();
        });
    }
}
