namespace Fx;
static class Cors
{
    static void Add(Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions o)
    {
        o.AddPolicy("public", p => p.AllowAnyOrigin().AllowAnyHeader());
        o.AddPolicy("app", p => p.WithOrigins("https://app.example.com").AllowCredentials());
    }
}