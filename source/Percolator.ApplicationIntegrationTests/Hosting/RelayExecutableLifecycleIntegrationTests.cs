namespace Percolator.ApplicationIntegrationTests.Hosting;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Relay.Adapters.Cli;
using Percolator.Relay.Adapters.Environment;
using Program = Percolator.Relay.Program;

/// <summary>
/// S7 — the real <c>Percolator.Relay</c> executable end-to-end on Postgres:
/// <c>init</c> → <c>identity</c> → <c>migrate</c> → <c>serve</c> (background) →
/// <c>healthcheck</c> → two personas apply via wire <c>RegisterMailbox</c> →
/// <c>admin registrations list/approve</c> → personas link, publish prekeys,
/// pair over an invite URL, and exchange an E2EE message → clean shutdown.
/// Covers the relay binary + Percolator.Infrastructure.Postgres + the client
/// stack with zero duplicated composition wiring.
/// </summary>
[TestFixture]
public sealed class RelayExecutableLifecycleIntegrationTests
{
    [Test]
    public async Task OperatorVerbsAndClientLifecycle_OnRealPostgres()
    {
        var postgres = PostgresIntegrationFixture.RequirePostgres();
        await PostgresIntegrationFixture.ResetAsync().ConfigureAwait(false);

        var root = Path.Combine(Path.GetTempPath(), $"percolator-relay-e2e-{Guid.NewGuid():N}");
        var secretsDir = Path.Combine(root, "secrets");
        var blobRoot = Path.Combine(root, "blobs");
        var passwordFile = Path.Combine(root, "postgres_password");
        Directory.CreateDirectory(root);
        try
        {
            // PASSWORDFILE is the only credential channel — PASSWORD fails closed.
            // SecretFileReader rejects group/world-readable files on Linux.
            File.WriteAllText(passwordFile, postgres.Password);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(passwordFile, UnixFileMode.UserRead);
            }

            // 1. init --out <dir> → 0400 key material + RELAYIDENTITYID line.
            var (initCode, initOut) = await RunCapturedAsync(
                ["init", "--out", secretsDir], new DictionaryEnvVarSource()).ConfigureAwait(false);
            initCode.Should().Be((int)HostExitCode.Success);
            var pinnedIdentity = ParseKeyValue(initOut, "RELAYIDENTITYID");
            pinnedIdentity.Should().NotBeNullOrEmpty();

            var signingPublicKeyPath = Path.Combine(secretsDir, "relay_signing_public_key");
            var signingPrivateKeyPath = Path.Combine(secretsDir, "relay_signing_private_key");
            var serverSecretParamsPath = Path.Combine(secretsDir, "relay_server_secret_params");
            File.Exists(signingPublicKeyPath).Should().BeTrue();
            File.Exists(signingPrivateKeyPath).Should().BeTrue();
            File.Exists(serverSecretParamsPath).Should().BeTrue();
            if (OperatingSystem.IsLinux())
            {
                File.GetUnixFileMode(signingPrivateKeyPath).Should().Be(UnixFileMode.UserRead,
                    "init finalizes secret files to 0400 — SecretFileReader rejects anything looser");
            }

            var relaySigningKey = IdentityKey.FromSpan(await File.ReadAllBytesAsync(signingPublicKeyPath)
                .ConfigureAwait(false));
            var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relaySigningKey);
            relayIdentityId.ToString().Should().Be(pinnedIdentity);

            var transportPort = ProbeFreeTcpPort();
            var env = new DictionaryEnvVarSource(new Dictionary<string, string>
            {
                ["PERCOLATOR_RELAY__SECRETS__SIGNINGPRIVATEKEYFILE"] = signingPrivateKeyPath,
                ["PERCOLATOR_RELAY__SECRETS__SIGNINGPUBLICKEYFILE"] = signingPublicKeyPath,
                ["PERCOLATOR_RELAY__SECRETS__SERVERSECRETPARAMSFILE"] = serverSecretParamsPath,
                ["PERCOLATOR_RELAY__POSTGRES__HOST"] = postgres.Host,
                ["PERCOLATOR_RELAY__POSTGRES__PORT"] = postgres.Port.ToString(),
                ["PERCOLATOR_RELAY__POSTGRES__DATABASE"] = postgres.Database,
                ["PERCOLATOR_RELAY__POSTGRES__USERNAME"] = postgres.Username,
                ["PERCOLATOR_RELAY__POSTGRES__PASSWORDFILE"] = passwordFile,
                // Testcontainers Postgres has ssl=off; Disable is loopback-only.
                ["PERCOLATOR_RELAY__POSTGRES__SSLMODE"] = "Disable",
                // DefaultCore keeps SwarmTracker (fixed UDP 3478) off.
                ["PERCOLATOR_RELAY__FEATURES"] = "DefaultCore",
                ["PERCOLATOR_RELAY__TRANSPORT__PORT"] = transportPort.ToString(),
                ["PERCOLATOR_RELAY__TRANSPORT__BINDADDRESS"] = "127.0.0.1",
                ["PERCOLATOR_RELAY__BLOBROOT"] = blobRoot,
                ["PERCOLATOR_RELAY__MIGRATIONPOLICY"] = "SkipMigrations",
                ["PERCOLATOR_RELAY__REGISTRATIONSTRATEGY"] = "ApprovalRequired",
                ["PERCOLATOR_RELAY__RELAYIDENTITYID"] = pinnedIdentity!,
            });

            // 2. identity → derives the same id from the public key alone.
            var (identityCode, identityOut) = await RunCapturedAsync(["identity"], env).ConfigureAwait(false);
            identityCode.Should().Be((int)HostExitCode.Success);
            ParseKeyValue(identityOut, "RELAYIDENTITYID").Should().Be(pinnedIdentity);

            // 3. migrate → DDL one-shot against the real database.
            var (migrateCode, _) = await RunCapturedAsync(["migrate"], env).ConfigureAwait(false);
            migrateCode.Should().Be((int)HostExitCode.Success);

            // 4. serve in the background — blocks on WaitForShutdownAsync(ct).
            using var serveCts = new CancellationTokenSource();
            var serveTask = Task.Run(
                () => Program.RunAsync(["serve"], env, serveCts.Token));

            try
            {
                // 5. healthcheck — poll until Kestrel binds (single-shot would
                //    race the bind and report ConnectionRefused → Unhealthy).
                var deadline = DateTime.UtcNow.AddSeconds(15);
                int healthCode;
                do
                {
                    if (serveTask.IsCompleted)
                    {
                        Assert.Fail($"serve exited {await serveTask.ConfigureAwait(false)} before the healthcheck could pass");
                    }
                    healthCode = await Program.RunAsync(["healthcheck"], env).ConfigureAwait(false);
                    if (healthCode == (int)HostExitCode.Success)
                    {
                        break;
                    }
                    await Task.Delay(200).ConfigureAwait(false);
                } while (DateTime.UtcNow < deadline);
                healthCode.Should().Be((int)HostExitCode.Success,
                    "serve must be reachable on the transport listener within the probe window");

                // 6. Two personas apply over real gRPC → PendingApproval.
                await using var topology = new TestNetworkTopology();
                var applicantA = await topology.Persona("OperatorTestA").BuildAsync().ConfigureAwait(false);
                var applicantB = await topology.Persona("OperatorTestB").BuildAsync().ConfigureAwait(false);
                var endpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", transportPort);

                var applyA = await applicantA.ApplyForMailboxAsync(endpoint, relaySigningKey).ConfigureAwait(false);
                applyA.IsFailure.Should().BeTrue();
                applyA.Error!.Code.Should().Be("RELAY_REGISTRATION_PENDING_APPROVAL");
                var applyB = await applicantB.ApplyForMailboxAsync(endpoint, relaySigningKey).ConfigureAwait(false);
                applyB.Error!.Code.Should().Be("RELAY_REGISTRATION_PENDING_APPROVAL");

                // 7. admin registrations list → both applicants; approve both.
                var (listCode, listOut) = await RunCapturedAsync(
                    ["admin", "registrations", "list"], env).ConfigureAwait(false);
                listCode.Should().Be((int)HostExitCode.Success);
                var listed = ParseValues(listOut, "applicant");
                listed.Should().Contain(applicantA.IdentityId.ToString());
                listed.Should().Contain(applicantB.IdentityId.ToString());

                foreach (var applicant in new[] { applicantA, applicantB })
                {
                    var (approveCode, _) = await RunCapturedAsync(
                        ["admin", "registrations", "approve", applicant.IdentityId.ToString()], env)
                        .ConfigureAwait(false);
                    approveCode.Should().Be((int)HostExitCode.Success);
                }

                // 8. Full link (provisioning now succeeds) + prekey publish,
                //    then the real invite-pair handshake and an E2EE message.
                await applicantA.LinkRelayAsync(endpoint, relaySigningKey).ConfigureAwait(false);
                await applicantB.LinkRelayAsync(endpoint, relaySigningKey).ConfigureAwait(false);

                var driver = await topology
                    .ConnectViaInviteUrlAsync(applicantA, applicantB, endpoint, relayIdentityId)
                    .ConfigureAwait(false);
                await driver.SendAndAwaitAsync(applicantA, "hello through the real relay").ConfigureAwait(false);
            }
            finally
            {
                // 9. Cancel → RelayShutdownWorkflow → exit 0.
                await serveCts.CancelAsync().ConfigureAwait(false);
                var completed = await Task.WhenAny(serveTask, Task.Delay(TimeSpan.FromSeconds(15)))
                    .ConfigureAwait(false);
                completed.Should().Be(serveTask, "serve must shut down within 15s of cancellation");
                (await serveTask.ConfigureAwait(false)).Should().Be((int)HostExitCode.Success);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { /* best-effort temp cleanup */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Runs a verb with stdout redirected so the machine-parseable
    /// <c>key=value</c> contract can be asserted. Line-prefix parsing only —
    /// a concurrent serve host's warning logs can interleave.
    /// </summary>
    private static async Task<(int ExitCode, string Stdout)> RunCapturedAsync(
        string[] argv, IEnvVarSource env, CancellationToken ct = default)
    {
        var original = Console.Out;
        var writer = new StringWriter();
        Console.SetOut(writer);
        try
        {
            var code = await Program.RunAsync(argv, env, ct).ConfigureAwait(false);
            return (code, writer.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private static string? ParseKeyValue(string stdout, string key) =>
        ParseValues(stdout, key).FirstOrDefault();

    private static List<string> ParseValues(string stdout, string key) =>
        stdout.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith($"{key}=", StringComparison.Ordinal))
            .Select(line => line[(key.Length + 1)..].Split(' ', 2)[0])
            .ToList();

    private static int ProbeFreeTcpPort()
    {
        // DEC-CANONICAL-PORT-RANGE: serve rejects ports outside 5100–5199, so the
        // probe must pick a free port inside the canonical range.
        for (var candidate = 5100; candidate <= 5199; candidate++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, candidate);
                listener.Start();
                listener.Stop();
                return candidate;
            }
            catch (System.Net.Sockets.SocketException)
            {
            }
        }

        throw new InvalidOperationException("No free TCP port in canonical relay range 5100-5199.");
    }
}
