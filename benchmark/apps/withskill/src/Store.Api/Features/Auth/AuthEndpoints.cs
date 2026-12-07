using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Store.Api.Data;

namespace Store.Api.Features.Auth;

public sealed record TokenRequest([Required, MaxLength(100)] string Username, [Required, MaxLength(200)] string Password);

public sealed record TokenResponse(string AccessToken);

internal static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    private static readonly PasswordHasher<User> Hasher = new();

    // Hash of a random value, verified when the user does not exist so both paths cost the same (no user enumeration by timing).
    private static readonly string DummyHash = Hasher.HashPassword(new User { Username = "", PasswordHash = "" }, Guid.NewGuid().ToString());

    public static void MapAuth(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/auth/token", IssueToken)
            .WithTags("Auth")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy);

    private static async Task<Results<Ok<TokenResponse>, UnauthorizedHttpResult>> IssueToken(
        TokenRequest req, StoreDbContext db, IOptions<JwtOptions> jwtOptions, TimeProvider clock, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == req.Username, ct);
        var result = Hasher.VerifyHashedPassword(user ?? new User { Username = "", PasswordHash = "" }, user?.PasswordHash ?? DummyHash, req.Password);
        if (user is null || result == PasswordVerificationResult.Failed)
        {
            return TypedResults.Unauthorized();
        }

        var jwt = jwtOptions.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(jwt.AccessTokenMinutes),
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Claim(JwtRegisteredClaimNames.UniqueName, user.Username),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ]),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)), SecurityAlgorithms.HmacSha256),
        });

        return TypedResults.Ok(new TokenResponse(token));
    }
}
