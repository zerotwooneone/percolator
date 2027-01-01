namespace Percolator.ApplicationIntegrationTests.Harness.Builders;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.ValueObjects;

public sealed class FileTransferBundleBuilder
{
    private readonly TestPersonaNode _sender;
    private readonly ChannelId _channelId;
    private readonly IReadOnlyList<TestPersonaNode> _recipients;
    private readonly string _tempRoot;
    private readonly string _bundleName;
    private readonly List<(string RelativePath, int SizeBytes, int Seed)> _files = new();
    private DirectWanPolicy _wanPolicy = DirectWanPolicy.DisabledByDefault;

    public FileTransferBundleBuilder(
        TestPersonaNode sender,
        ChannelId channelId,
        IReadOnlyList<TestPersonaNode> recipients,
        string tempRoot,
        string bundleName = "TestBundle")
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _channelId = channelId;
        _recipients = recipients ?? throw new ArgumentNullException(nameof(recipients));
        _tempRoot = tempRoot ?? throw new ArgumentNullException(nameof(tempRoot));
        _bundleName = bundleName;
    }

    public FileTransferBundleBuilder WithDeterministicFile(string relativePath, int sizeBytes, int seed)
    {
        _files.Add((relativePath, sizeBytes, seed));
        return this;
    }

    public FileTransferBundleBuilder WithWanPolicy(DirectWanPolicy policy)
    {
        _wanPolicy = policy;
        return this;
    }

    public async Task<SwarmTransferDriver> InitiateAsync()
    {
        string sourceDir = Path.Combine(_tempRoot, $"src_{Guid.NewGuid():N}");
        Directory.CreateDirectory(sourceDir);

        var expectedHashes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var relPaths = new List<SanitizedRelativePath>(_files.Count);

        foreach (var (relativePath, sizeBytes, seed) in _files)
        {
            string fullPath = Path.Combine(sourceDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var data = new byte[sizeBytes];
            new Random(seed).NextBytes(data);
            await File.WriteAllBytesAsync(fullPath, data).ConfigureAwait(false);
            expectedHashes[relativePath] = SHA256.HashData(data);
            relPaths.Add(SanitizedRelativePath.Parse(relativePath));
        }

        TransferSessionId sessionId;
        SwarmRendezvousId rendezvousId;
        using (var scope = _sender.Services.CreateScope())
        {
            var actions = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
            var initResult = await actions.InitiateTransferAsync(
                _channelId,
                _sender.IdentityId,
                _recipients.Select(r => r.IdentityId).ToArray(),
                RootDirectoryPath.Parse(sourceDir),
                relPaths,
                _wanPolicy,
                RootBundleName.Parse(_bundleName)).ConfigureAwait(false);

            initResult.IsSuccess.Should().BeTrue(initResult.IsFailure ? initResult.Error.Description : null);
            sessionId = initResult.Value;

            var transportStore = scope.ServiceProvider.GetRequiredService<ITransferSessionTransportStore>();
            var ctx = await transportStore.GetTransportContextAsync(sessionId).ConfigureAwait(false);
            ctx.Should().NotBeNull();
            rendezvousId = ctx!.SwarmRendezvousId;
        }

        return new SwarmTransferDriver(sessionId, rendezvousId, expectedHashes, _tempRoot);
    }
}

public sealed class SwarmTransferDriver
{
    public TransferSessionId SessionId { get; }
    public SwarmRendezvousId RendezvousId { get; }
    public IReadOnlyDictionary<string, byte[]> ExpectedFileHashes { get; }
    private readonly string _tempRoot;

    public SwarmTransferDriver(
        TransferSessionId sessionId,
        SwarmRendezvousId rendezvousId,
        IReadOnlyDictionary<string, byte[]> expectedFileHashes,
        string tempRoot)
    {
        SessionId = sessionId;
        RendezvousId = rendezvousId;
        ExpectedFileHashes = expectedFileHashes;
        _tempRoot = tempRoot;
    }

    public async Task WaitForPendingOffersAsync(TimeSpan timeout, params TestPersonaNode[] recipients)
    {
        foreach (var recipient in recipients)
        {
            await WaitForSessionInDbAsync(recipient, TransferSessionState.PendingConsent, timeout).ConfigureAwait(false);
            await WaitForTransportContextInDbAsync(recipient, timeout).ConfigureAwait(false);
        }
    }

    public async Task<string> AcceptOnlyAsync(TestPersonaNode recipient)
    {
        string destDir = Path.Combine(_tempRoot, $"dst_{recipient.DisplayName}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(destDir);

        using var scope = recipient.Services.CreateScope();
        var actions = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
        var acceptResult = await actions.AcceptTransferAsync(SessionId, RootDirectoryPath.Parse(destDir)).ConfigureAwait(false);
        acceptResult.IsSuccess.Should().BeTrue(acceptResult.IsFailure ? acceptResult.Error.Description : null);
        return destDir;
    }

    public async Task AcceptAndAwaitVerifiedSeedingAsync(TimeSpan timeout, params TestPersonaNode[] recipients)
    {
        var destDirs = new Dictionary<TestPersonaNode, string>();
        foreach (var recipient in recipients)
        {
            destDirs[recipient] = await AcceptOnlyAsync(recipient).ConfigureAwait(false);
        }

        foreach (var recipient in recipients)
        {
            var completed = await WaitForRuntimeStateAsync(recipient, TransferSessionState.Seeding, timeout).ConfigureAwait(false);
            completed.IsDownloadComplete.Should().BeTrue($"{recipient.DisplayName} should complete 100% of transfer");

            string destDir = destDirs[recipient];
            await WaitForFileHashesAsync(destDir, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            Directory.GetFiles(destDir, "*.part", SearchOption.AllDirectories)
                .Should().BeEmpty($"{recipient.DisplayName} should have zero .part remnants after completion");
        }
    }

    public async Task StopSeedingAndAssertCleanTeardownAsync(TestRelayServer relay, params TestPersonaNode[] participants)
    {
        foreach (var participant in participants)
        {
            using var scope = participant.Services.CreateScope();
            var actions = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
            await actions.StopSeedingAsync(SessionId).ConfigureAwait(false);
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            bool allZero = participants.All(p => p.Services.GetRequiredService<ITransferPeerTransport>().ActiveConnectionCount == 0)
                           && relay.SwarmTrackerRegistry.GetActivePeerCount(RendezvousId.Span) == 0;
            if (allZero)
            {
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        foreach (var p in participants)
        {
            p.Services.GetRequiredService<ITransferPeerTransport>().ActiveConnectionCount.Should().Be(0, $"{p.DisplayName} leaked open sockets");
        }

        relay.SwarmTrackerRegistry.GetActivePeerCount(RendezvousId.Span).Should().Be(0, "SwarmTracker must have zero active peers after teardown");
    }

    private async Task WaitForSessionInDbAsync(TestPersonaNode node, TransferSessionState expectedState, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = node.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<ITransferSessionRepository>();
            var session = await repo.GetSessionByIdAsync(SessionId, cts.Token).ConfigureAwait(false);
            if (session != null && session.State == expectedState)
            {
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for session {SessionId.Value} on {node.DisplayName} to reach DB state {expectedState}.");
    }

    private async Task WaitForTransportContextInDbAsync(TestPersonaNode node, TimeSpan timeout)
    {
        // The offer handler commits the session row and the transport-context row as two
        // separate writes — PendingConsent is observable before the context lands, so
        // accepting on the session signal alone can beat the second commit.
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            using var scope = node.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ITransferSessionTransportStore>();
            if (await store.GetTransportContextAsync(SessionId, cts.Token).ConfigureAwait(false) != null)
            {
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for transport context {SessionId.Value} on {node.DisplayName}.");
    }

    private async Task<TransferSession> WaitForRuntimeStateAsync(TestPersonaNode node, TransferSessionState expectedState, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            var runtime = node.Services.GetRequiredService<ITransferSessionRuntime>();
            var session = runtime.GetActiveSession(SessionId);
            if (session != null && session.State == expectedState)
            {
                return session;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for session {SessionId.Value} on {node.DisplayName} to reach runtime state {expectedState}.");
    }

    private async Task WaitForFileHashesAsync(string destDir, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!cts.IsCancellationRequested)
        {
            bool allMatch = true;
            foreach (var (relPath, expectedHash) in ExpectedFileHashes)
            {
                string fullPath = Path.Combine(destDir, relPath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(fullPath))
                {
                    allMatch = false;
                    break;
                }

                try
                {
                    var actualBytes = await File.ReadAllBytesAsync(fullPath, cts.Token).ConfigureAwait(false);
                    if (!SHA256.HashData(actualBytes).SequenceEqual(expectedHash))
                    {
                        allMatch = false;
                        break;
                    }
                }
                catch (IOException)
                {
                    allMatch = false;
                    break;
                }
            }

            if (allMatch)
            {
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) break;
            }
            catch (OperationCanceledException) { break; }
        }

        throw new TimeoutException($"Timed out waiting for bit-exact SHA-256 match in {destDir}.");
    }
}
