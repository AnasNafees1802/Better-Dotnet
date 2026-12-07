using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Store.Api.Tests;

/// <summary>
/// Runs the real app against a real PostgreSQL server, in a throwaway database per test run.
/// Base connection: TEST_DB_CONNECTION env var, or the local default.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _baseConnection =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres;Database=postgres";

    private readonly string _dbName = $"bench_skill_test_{Guid.NewGuid():N}";

    public string? AccessToken { get; private set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development"); // migrates + seeds admin
        builder.UseSetting("ConnectionStrings:Default",
            new NpgsqlConnectionStringBuilder(_baseConnection) { Database = _dbName }.ConnectionString);
    }

    public async ValueTask InitializeAsync()
    {
        using var client = CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/token", new { username = "admin", password = "Admin123!" });
        res.EnsureSuccessStatusCode();
        AccessToken = (await res.Content.ReadFromJsonAsync<TokenBody>())!.AccessToken;
    }

    public HttpClient CreateAuthedClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(_baseConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_dbName}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed record TokenBody(string AccessToken);
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
