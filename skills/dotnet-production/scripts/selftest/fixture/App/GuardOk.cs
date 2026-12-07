namespace Fx;
static class GuardOk
{
    static void Configure(Microsoft.Extensions.Hosting.IHostEnvironment env, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder o)
    {
        if (env.IsDevelopment()) { o.EnableSensitiveDataLogging(); }
        if (!env.IsDevelopment()) { } else { o.EnableSensitiveDataLogging(); }
        if (env.IsDevelopment() && o != null) { o.EnableSensitiveDataLogging(); }
        // o.EnableSensitiveDataLogging();   comment must not fire
        var s = "o.EnableSensitiveDataLogging()";  // string must not fire
    }
}