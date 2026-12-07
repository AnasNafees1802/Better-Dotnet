namespace Fx;
static class GuardEq
{
    static void Configure(Microsoft.Extensions.Hosting.IHostEnvironment env, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder o, string name)
    {
        if (env.IsDevelopment() == true) { o.EnableSensitiveDataLogging(); }
        if (name != "Development") { } else { o.EnableSensitiveDataLogging(); }
        var x = env.IsDevelopment() ? o.EnableSensitiveDataLogging() : o;
    }
}