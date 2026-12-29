namespace Percolator.ApplicationIntegrationTests.Harness;

/// <summary>
/// Relay persistence provider selector for provider-parameterized
/// <c>[TestCase]</c> scenarios (§4.2 provider parity). Postgres legs resolve the
/// shared <see cref="PostgresIntegrationFixture"/> and must call
/// <see cref="PostgresIntegrationFixture.RequirePostgres"/> +
/// <see cref="PostgresIntegrationFixture.ResetAsync"/> before booting a relay —
/// see <see cref="TestRelayServerBootstrap"/>.
/// </summary>
public enum RelayPersistenceProvider
{
    Sqlite,
    Postgres,
}
