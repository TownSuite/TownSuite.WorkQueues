namespace TownSuite.WorkQueues.Server.Testing;

/// <summary>
/// Container images for the Testcontainers-backed tests. Testcontainers 4.10+ wants the image
/// passed to the builder; these are the images its parameterless builders used to default to,
/// so the tests run against the same servers as before.
/// </summary>
internal static class TestImages
{
    public const string Redis    = "redis:7.0";
    public const string Postgres = "postgres:15.1";
    public const string MsSql    = "mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04";
}
