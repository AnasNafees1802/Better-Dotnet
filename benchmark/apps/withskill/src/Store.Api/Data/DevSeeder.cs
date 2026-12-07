using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Store.Api.Data;

/// <summary>Development only: applies migrations and seeds the dev admin user.</summary>
internal static class DevSeeder
{
    public static async Task MigrateAndSeedAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        var cfg = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        await db.Database.MigrateAsync(ct);

        var username = cfg["Seed:AdminUsername"];
        var password = cfg["Seed:AdminPassword"];
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password)
            || await db.Users.AnyAsync(u => u.Username == username, ct))
        {
            return;
        }

        var user = new User { Username = username, PasswordHash = "" };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, password);
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // Another instance seeded concurrently.
        }
    }
}
