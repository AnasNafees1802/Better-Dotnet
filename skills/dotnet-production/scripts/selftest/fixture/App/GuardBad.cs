namespace Fx;
static class GuardBad
{
    static void Configure(Microsoft.Extensions.Hosting.IHostEnvironment env, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder o)
    {
        if (!env.IsDevelopment()) { o.EnableSensitiveDataLogging(); }
    }
}