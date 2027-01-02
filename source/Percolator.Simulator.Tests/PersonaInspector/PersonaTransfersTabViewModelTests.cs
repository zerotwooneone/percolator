namespace Percolator.Simulator.Tests.PersonaInspector;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.PersonaInspector;
using Percolator.Simulator.Platform;
using R3;

[TestFixture]
public sealed class PersonaTransfersTabViewModelTests
{
    private Mock<IPersonaNodeFacade> _facade = null!;
    private Mock<ISimulatorFilePickerService> _filePicker = null!;
    private List<TransferSessionReadModel> _sessions = null!;
    private PublicIdentityId _remotePeerId;
    private SynchronizationContext? _previousContext;

    [SetUp]
    public void SetUp()
    {
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());

        _remotePeerId = PublicIdentityId.New();
        _sessions = new List<TransferSessionReadModel>();

        _facade = new Mock<IPersonaNodeFacade>();
        _facade.SetupGet(f => f.Events).Returns(new Subject<PersonaDomainEvent>());
        _facade.Setup(f => f.GetFileTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _sessions.ToList());
        _facade.Setup(f => f.AcceptFileTransferAsync(
                It.IsAny<TransferSessionId>(), It.IsAny<RootDirectoryPath>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        _filePicker = new Mock<ISimulatorFilePickerService>();
    }

    [TearDown]
    public void TearDown() => SynchronizationContext.SetSynchronizationContext(_previousContext);

    private PersonaTransfersTabViewModel CreateVm(TimeProvider? timeProvider = null) =>
        new(_facade.Object, _filePicker.Object, timeProvider);

    private async Task ChooseFolderAsync(PersonaTransfersTabViewModel vm, string path = @"C:\Downloads\AutoAccept")
    {
        _filePicker.Setup(p => p.PickFolderAsync(It.IsAny<string>())).ReturnsAsync(path);
        await vm.ChooseAutoAcceptFolderAsync(CancellationToken.None);
    }

    private static TransferSessionReadModel Session(
        TransferSessionId id,
        PublicIdentityId peer,
        TransferSessionState state = TransferSessionState.PendingConsent,
        string name = "bundle.tar") =>
        new(
            id,
            RootBundleName.Parse(name),
            peer,
            new TransferTopology.IncomingStaged(peer),
            null,
            TotalBundleBytes.FromBytes(1000),
            TotalBundleBytes.FromBytes(0),
            TotalBundleBytes.FromBytes(0),
            SeedRatio.FromMultiplier(0),
            SeedRatio.FromMultiplier(1.0),
            CompletedChunkCount.FromInt(0),
            ChunkCount.FromInt(10),
            TransferBandwidth.FromBytesPerSecond(0),
            TransferBandwidth.FromBytesPerSecond(0),
            StreamCount.Default,
            PeerCount.FromInt(1),
            state,
            TransferRole.Recipient,
            DateTimeOffset.UtcNow,
            null);

    private int AcceptCallCount => _facade.Invocations
        .Count(i => i.Method.Name == nameof(IPersonaNodeFacade.AcceptFileTransferAsync));

    private int GetTransfersCallCount => _facade.Invocations
        .Count(i => i.Method.Name == nameof(IPersonaNodeFacade.GetFileTransfersAsync));

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(20);
        }

        condition().Should().BeTrue(because);
    }

    [Test]
    public async Task RefreshTransfersAsync_DiffsRowsBySessionId()
    {
        var keep = TransferSessionId.New();
        var drop = TransferSessionId.New();
        _sessions.Add(Session(keep, _remotePeerId, TransferSessionState.PendingConsent, "keep.tar"));
        _sessions.Add(Session(drop, _remotePeerId, TransferSessionState.PendingConsent, "drop.tar"));
        using var vm = CreateVm();

        await WaitForAsync(() => vm.Transfers.Count == 2, "ctor eager load should populate both rows");
        vm.Transfers.Select(r => r.SessionId).Should().BeEquivalentTo([keep, drop]);

        // Remove one, change the other's state, and a third session is absent — diff by id.
        _sessions.RemoveAll(s => s.SessionId == drop);
        _sessions[0] = Session(keep, _remotePeerId, TransferSessionState.InFlight, "keep.tar");

        await vm.RefreshTransfersAsync(CancellationToken.None);

        vm.Transfers.Should().ContainSingle();
        var row = vm.Transfers[0];
        row.SessionId.Should().Be(keep);
        row.IsInFlight.Should().BeTrue();
        row.IsPendingConsent.Should().BeFalse();
    }

    [Test]
    public async Task AutoAccept_PendingRowsAreAcceptedOncePerSession()
    {
        var sessionId = TransferSessionId.New();
        _sessions.Add(Session(sessionId, _remotePeerId));
        using var vm = CreateVm();
        await ChooseFolderAsync(vm);

        await vm.RefreshTransfersAsync(CancellationToken.None);
        AcceptCallCount.Should().Be(1);

        // Still pending on the next poll — the dedup set must not re-accept.
        await vm.RefreshTransfersAsync(CancellationToken.None);
        AcceptCallCount.Should().Be(1);
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task AutoAccept_FailedResult_RemovesDedupIdAndRetriesNextRefresh()
    {
        var sessionId = TransferSessionId.New();
        _sessions.Add(Session(sessionId, _remotePeerId));
        var shouldFail = true;
        _facade.Setup(f => f.AcceptFileTransferAsync(sessionId, It.IsAny<RootDirectoryPath>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => shouldFail
                ? DomainResult.Failure(new DomainError("IO", "disk full"))
                : DomainResult.Success());

        using var vm = CreateVm();
        await ChooseFolderAsync(vm);

        await vm.RefreshTransfersAsync(CancellationToken.None);
        AcceptCallCount.Should().Be(1);
        vm.ErrorMessage.Should().Contain("Auto-accept failed");

        shouldFail = false;
        await vm.RefreshTransfersAsync(CancellationToken.None);
        AcceptCallCount.Should().Be(2);
    }

    [Test]
    public async Task AutoAccept_ThrownException_DoesNotAbortRemainingRowsOrKillRefresh()
    {
        var bad = TransferSessionId.New();
        var good = TransferSessionId.New();
        _sessions.Add(Session(bad, _remotePeerId, TransferSessionState.PendingConsent, "bad.tar"));
        _sessions.Add(Session(good, _remotePeerId, TransferSessionState.PendingConsent, "good.tar"));
        _facade.Setup(f => f.AcceptFileTransferAsync(bad, It.IsAny<RootDirectoryPath>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("transport blew up"));

        using var vm = CreateVm();
        await ChooseFolderAsync(vm);

        // The throw must not escape RefreshTransfersAsync — the R3 polling
        // subscription terminates on unhandled exceptions (bug regression test).
        Func<Task> act = () => vm.RefreshTransfersAsync(CancellationToken.None);
        await act.Should().NotThrowAsync();

        AcceptCallCount.Should().Be(2, "one row's throw must not abort the remaining pending rows");
        vm.ErrorMessage.Should().Contain("Auto-accept error");

        // The failed id was removed from the dedup set — next refresh retries it
        // and succeeds (default mock returns Success).
        await vm.RefreshTransfersAsync(CancellationToken.None);
        AcceptCallCount.Should().Be(3, "the failed session should be retried on the next refresh");
    }

    [Test]
    public async Task AutoAcceptFolder_UncheckedBeforePick_StaysDisabled()
    {
        using var vm = CreateVm();

        vm.IsAutoAcceptEnabled = true;

        vm.IsAutoAcceptEnabled.Should().BeFalse("no folder chosen — nothing to accept into");
        vm.HasAutoAcceptFolder.Should().BeFalse();

        await ChooseFolderAsync(vm);

        vm.IsAutoAcceptEnabled.Should().BeTrue();
        vm.HasAutoAcceptFolder.Should().BeTrue();
        vm.AutoAcceptFolderText.Should().Be(@"C:\Downloads\AutoAccept");
    }

    [Test]
    public async Task Polling_OnlyRefreshesWhileIsPollingActive()
    {
        var fakeTime = new FakeTimeProvider();
        using var vm = CreateVm(fakeTime);

        await WaitForAsync(() => GetTransfersCallCount == 1, "ctor performs the eager initial load");

        // Inactive: advancing time fires no refreshes.
        fakeTime.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(200);
        GetTransfersCallCount.Should().Be(1);

        // Active: each tick refreshes.
        vm.IsPollingActive = true;
        fakeTime.Advance(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => GetTransfersCallCount >= 3, "two ticks while active should refresh twice");
    }
}
