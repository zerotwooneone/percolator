using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Delivery;

[TestFixture]
public sealed class RelayEndpointScanWorkflowTests
{
    private static readonly RelayHost Host = RelayHost.Create("relay.example.com").Value!;
    private static readonly PortRange Range = PortRange.DefaultDynamicRange;

    [Test]
    public async Task Scan_CanonicalPortVerified_ReturnsSingleCandidate()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int> { 5100 });
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int> { 5100 });
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);

        var result = await sut.ScanAsync(Host, Range, progress: null!, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Should().ContainSingle().Which.Endpoint.Port.Should().Be(5100);
        provisioner.ProbeCalls.Should().ContainSingle().Which.Port.Should().Be(5100,
            "Phase B only runs PoP verification on TCP-open ports");
    }

    [Test]
    public async Task Scan_OnlyLaterPortVerified_ReturnsOnlyThatCandidate()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int> { 5107, 5144 });
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int> { 5144 });
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);

        var result = await sut.ScanAsync(Host, Range, progress: null!, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Should().ContainSingle().Which.Endpoint.Port.Should().Be(5144);
        provisioner.ProbeCalls.Should().HaveCount(2);
    }

    [Test]
    public async Task Scan_MultipleVerifiedPorts_ReturnsAllCandidatesAscending()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int> { 5100, 5123, 5144 });
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int> { 5100, 5123, 5144 });
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);

        var result = await sut.ScanAsync(Host, Range, progress: null!, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Select(c => c.Endpoint.Port).Should().Equal(
            new int?[] { 5100, 5123, 5144 },
            "every verified port is returned — the user picks, the scan must not pick the first win");
        result.Value!.Select(c => c.RelayIdentityId).Should().OnlyHaveUniqueItems();
    }

    [Test]
    public async Task Scan_TcpOpenButPoPRejectedOnAll_FailsNoRelayFound()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int> { 5100, 5120 });
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int>());
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);

        var result = await sut.ScanAsync(Host, Range, progress: null!, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("NO_RELAY_FOUND");
        provisioner.ProbeCalls.Should().HaveCount(2);
    }

    [Test]
    public async Task Scan_AllPortsClosed_FailsNoRelayFound()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int>());
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int>());
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);

        var result = await sut.ScanAsync(Host, Range, progress: null!, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        provisioner.ProbeCalls.Should().BeEmpty("Phase B is skipped when nothing accepts TCP");
    }

    [Test]
    public async Task Scan_PerPortProbeFault_DoesNotAbortSweep()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int> { 5100 })
        {
            FaultingPorts = new HashSet<int> { 5123, 5150 }
        };
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int> { 5100 });
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);

        var result = await sut.ScanAsync(Host, Range, progress: null!, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        probe.ProbeCalls.Should().Be(Range.MaxPort - Range.MinPort + 1,
            "every port is probed even when some fault");
    }

    [Test]
    public async Task Scan_Cancellation_ExitsPromptly()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int> { 5100 })
        {
            OnProbed = t => Task.Delay(Timeout.Infinite, t) // hang — only ct can release
        };
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int> { 5100 });
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);
        using var cts = new CancellationTokenSource();

        var scan = sut.ScanAsync(Host, Range, progress: null!, cts.Token);
        cts.Cancel();

        var act = () => scan;
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task Scan_ReportsProgressPerProbedPort()
    {
        var probe = new FakePortProbe(openPorts: new HashSet<int> { 5100 });
        var provisioner = new FakeProvisioner(verifiedPorts: new HashSet<int> { 5100 });
        var sut = new RelayEndpointScanWorkflow(probe, provisioner, NullLogger<RelayEndpointScanWorkflow>.Instance);
        var progress = new SyncProgress();

        var result = await sut.ScanAsync(Host, Range, progress, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var expected = Range.MaxPort - Range.MinPort + 1;
        progress.Reports.Should().HaveCountGreaterThanOrEqualTo(expected);
        progress.Reports.Last().VerifiedPort.Should().Be(5100);
        progress.Reports.Select(r => r.PortsProbed).Should().Contain(expected);
    }

    private sealed class SyncProgress : IProgress<RelayScanProgress>
    {
        private readonly object _gate = new();
        private readonly List<RelayScanProgress> _reports = new();
        public IReadOnlyList<RelayScanProgress> Reports { get { lock (_gate) return _reports.ToArray(); } }
        public void Report(RelayScanProgress value) { lock (_gate) _reports.Add(value); }
    }

    private sealed class FakePortProbe : IRelayPortProbe
    {
        private readonly HashSet<int> _openPorts;
        public HashSet<int> FaultingPorts { get; set; } = new();
        public Func<CancellationToken, Task>? OnProbed { get; set; }
        private int _probeCalls;
        public int ProbeCalls => _probeCalls;

        public FakePortProbe(HashSet<int> openPorts) => _openPorts = openPorts;

        public async Task<bool> IsOpenAsync(RelayHost host, int port, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _probeCalls);
            if (OnProbed is not null)
            {
                ct.ThrowIfCancellationRequested();
                await OnProbed(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            if (FaultingPorts.Contains(port))
            {
                throw new InvalidOperationException("simulated probe fault");
            }

            return _openPorts.Contains(port);
        }
    }

    private sealed class FakeProvisioner : IRelayMailboxProvisioner
    {
        private readonly HashSet<int> _verifiedPorts;
        public List<RelayEndpoint> ProbeCalls { get; } = new();

        public FakeProvisioner(HashSet<int> verifiedPorts) => _verifiedPorts = verifiedPorts;

        public Task<DomainResult<IdentityKey>> ProbeRelayIdentityAsync(
            RelayEndpoint endpoint, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            ProbeCalls.Add(endpoint);
            if (endpoint.Port.HasValue && _verifiedPorts.Contains(endpoint.Port.Value))
            {
                // Distinct key per port so each candidate derives a distinct RelayIdentityId.
                var keyBytes = new byte[32];
                BitConverter.GetBytes(endpoint.Port.Value).CopyTo(keyBytes, 0);
                return Task.FromResult(DomainResult<IdentityKey>.Success(
                    IdentityKey.FromBytes(keyBytes)));
            }

            return Task.FromResult(DomainResult<IdentityKey>.Failure(
                new DomainError("PROBE_FAILED", "not a relay")));
        }

        public Task<DomainResult<MailboxProvisioningStatus>> ProvisionMailboxAsync(
            PublicIdentityId ownerIdentityId, PublicIdentityId relayIdentityId,
            RelayEndpoint endpoint, MailboxTokenTriad tokens, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DomainResult> PublishPreKeyBundleAsync(
            PublicIdentityId ownerIdentityId, DeviceId deviceId, RelayEndpoint endpoint,
            MailboxTokenTriad tokens, uint newOneTimePreKeyCount, uint newPqOneTimePreKeyCount,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DomainResult<RelayPreKeyStatus>> GetPreKeyStatusAsync(
            DeviceId deviceId, RelayEndpoint endpoint, MailboxTokenTriad tokens,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
