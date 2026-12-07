using Npgsql;

namespace Store.Api.Data;

internal static class DbErrors
{
    /// <summary>SaveChanges wraps provider errors in DbUpdateException; ExecuteUpdate/ExecuteDelete throw them directly.</summary>
    public static bool IsUniqueViolation(this Exception ex) =>
        (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState == PostgresErrorCodes.UniqueViolation;
}
