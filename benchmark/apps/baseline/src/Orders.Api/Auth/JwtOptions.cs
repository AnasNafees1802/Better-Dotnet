using System.ComponentModel.DataAnnotations;

namespace Orders.Api.Auth;

public class JwtOptions
{
    public const string Section = "Jwt";

    [Required] public string Issuer { get; set; } = "";
    [Required] public string Audience { get; set; } = "";

    // HMAC-SHA256 key; must be at least 256 bits. Supply via secret store / env var (Jwt__SigningKey) outside Development.
    [Required, MinLength(32)] public string SigningKey { get; set; } = "";

    [Range(1, 1440)] public int AccessTokenMinutes { get; set; } = 60;
}
