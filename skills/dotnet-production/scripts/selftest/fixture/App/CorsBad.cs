namespace Fx;
static class CorsBad
{
    static void Add(Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions o)
    {
        o.AddPolicy("bad", p =>
        {
            p.SetIsOriginAllowed(_ => true)
             .AllowCredentials();
        });
    }
}