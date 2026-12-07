// Reference composition root for an ASP.NET Core (.NET 10) API with EF Core + PostgreSQL.
// Compiled with warnings-as-errors against templates/Directory.*.props. Copy what you need; delete what you do not.
// Packages: JwtBearer, OpenApi, Npgsql EF, EFCore.NamingConventions, HealthChecks EF, OpenTelemetry (+ Npgsql.OpenTelemetry).
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql; // TracerProviderBuilder.AddNpgsql() lives here
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// 1. Options, validated at startup (fail fast on bad config). Everything below reads options through DI,
//    so test hosts (WebApplicationFactory) can override configuration and validation always runs.
builder.Services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.Section)
    .ValidateDataAnnotations()
    .Validate(o => o.KeyBytes.Length >= 32, "Jwt:SigningKey must be Base64 of at least 32 random bytes.")
    .ValidateOnStart();

// 2. Kestrel hardening.
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 1_048_576; // 1 MB; raise per endpoint with [RequestSizeLimit]
});

// 3. Data. Pooled context; retries for transient faults (wrap manual transactions in the execution strategy).
builder.Services.AddDbContextPool<AppDbContext>((sp, o) =>
{
    var cs = sp.GetRequiredService<IConfiguration>().GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
    o.UseNpgsql(cs, npg => npg.EnableRetryOnFailure(5)).UseSnakeCaseNamingConvention();
    if (sp.GetRequiredService<IHostEnvironment>().IsDevelopment()) o.EnableDetailedErrors();
});
builder.Services.AddSingleton(TimeProvider.System);

// 4. AuthN/AuthZ: deny by default; endpoints opt out with AllowAnonymous().
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((o, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = jwt.Issuer,
            ValidateAudience = true, ValidAudience = jwt.Audience,
            ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30),
            ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(jwt.KeyBytes),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = "sub", RoleClaimType = "role",
        };
    });
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

// 5. Errors as RFC 9457 ProblemDetails, with trace id; validation for minimal APIs (.NET 10, in the shared framework).
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
    c.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? c.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddValidation();

// 6. Abuse protection.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddRequestTimeouts(o => o.DefaultPolicy = new() { Timeout = TimeSpan.FromSeconds(30) });
// Behind a reverse proxy / ingress: trust ONLY the proxies you list (ForwardedHeaders:KnownProxies = IPs,
// ForwardedHeaders:KnownNetworks = CIDRs). Without trusted proxies the middleware is not enabled, because
// trusting X-Forwarded-* from anyone lets clients spoof their IP (and bypass IP rate limits).
var knownProxies = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
var knownNetworks = builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
var useForwardedHeaders = knownProxies.Length > 0 || knownNetworks.Length > 0;
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var ip in knownProxies) o.KnownProxies.Add(System.Net.IPAddress.Parse(ip));
    foreach (var cidr in knownNetworks) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
});

// 7. OpenAPI, health, telemetry (traces + metrics + logs, exported over OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is set).
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>(tags: ["ready"]);
var otel = builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(builder.Environment.ApplicationName))
    .WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddNpgsql())
    .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation())
    .WithLogging();
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) otel.UseOtlpExporter();

var app = builder.Build();

// Middleware order matters.
if (useForwardedHeaders) app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();   // drop if TLS terminates at a proxy that already redirects
}
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers.XFrameOptions = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next(ctx);
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseRequestTimeouts();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    await using var scope = app.Services.CreateAsyncScope();          // dev only; use bundles/scripts in prod
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();
// app.MapProducts(); app.MapOrders();   // feature endpoint groups

await app.RunAsync();

public partial class Program; // for WebApplicationFactory<Program> in integration tests

internal sealed class JwtOptions
{
    public const string Section = "Jwt";
    [Required] public string Issuer { get; init; } = "";
    [Required] public string Audience { get; init; } = "";
    /// <summary>Base64 of >= 32 random bytes (openssl rand -base64 32). From user-secrets / env / vault, never appsettings.</summary>
    [Required] public string SigningKey { get; init; } = "";
    public byte[] KeyBytes
    {
        get { try { return Convert.FromBase64String(SigningKey); } catch (FormatException) { return []; } }
    }
}

internal sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
}

sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> log, IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception ex, CancellationToken ct)
    {
        if (ex is OperationCanceledException && ctx.RequestAborted.IsCancellationRequested)
        {
            // Client went away: nothing to send. Record it as 499 (client closed request), not 200 or 500.
            if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 499;
            return true;
        }
        log.LogError(ex, "Unhandled exception for {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        ctx.Response.StatusCode = ex is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError;
        return await problems.TryWriteAsync(new()
        {
            HttpContext = ctx,
            Exception = ex,
            ProblemDetails = { Title = "An unexpected error occurred." },   // never ex.Message to clients
        });
    }
}
