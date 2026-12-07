namespace Fx;
static class GuardAndElse
{
    static void Configure(Microsoft.Extensions.Hosting.IHostEnvironment env, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder o, bool flag)
    {
        if (!env.IsDevelopment() && flag) { }
        else { o.EnableSensitiveDataLogging(); }
    }
}