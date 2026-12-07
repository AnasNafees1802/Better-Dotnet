using System.ComponentModel.DataAnnotations;

namespace Store.Api.Features.Auth;

public sealed class JwtOptions
{
    public const string Section = "Jwt";

    [Required] public string Issuer { get; init; } = "";
    [Required] public string Audience { get; init; } = "";

    /// <summary>HS256 key, at least 32 bytes. Supply via user-secrets / environment / vault, never committed for prod.</summary>
    [Required, MinLength(32)] public string SigningKey { get; init; } = "";

    [Range(1, 60)] public int AccessTokenMinutes { get; init; } = 15;
}
