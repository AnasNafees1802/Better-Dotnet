namespace Fx;
static class GuardOr
{
    static void Configure(Microsoft.Extensions.Hosting.IHostEnvironment env, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder o, bool flag)
    {
        if (env.IsDevelopment() || flag) { o.EnableSensitiveDataLogging(); }
    }
}