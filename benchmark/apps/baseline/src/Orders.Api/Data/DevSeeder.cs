using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Orders.Api.Data;

public static class DevSeeder
{
    // Development only: applies migrations and ensures the demo admin user exists.
    public static async Task MigrateAndSeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();

        if (!await db.Users.AnyAsync(u => u.Username == "admin"))
        {
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
            var user = new User { Username = "admin", PasswordHash = "", Role = "Admin" };
            user.PasswordHash = hasher.HashPassword(user, "Admin123!");
            db.Users.Add(user);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation()) { /* seeded concurrently by another instance */ }
        }
    }
}
