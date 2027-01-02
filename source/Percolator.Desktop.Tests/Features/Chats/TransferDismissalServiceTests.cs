namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Chats.Services;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class TransferDismissalServiceTests
{
    private sealed class FakeDesktopSettingsRepository : IDesktopSettingsRepository
    {
        public string? StoredValue;
        public int WriteCount;

        public Task<IdentityLaunchSettings?> GetAsync(Guid identityId, CancellationToken ct = default) =>
            Task.FromResult<IdentityLaunchSettings?>(null);

        public Task<IReadOnlyList<(PublicIdentityId IdentityId, IdentityLaunchSettings Settings)>> GetAllAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(PublicIdentityId, IdentityLaunchSettings)>>(Array.Empty<(PublicIdentityId, IdentityLaunchSettings)>());

        public Task SaveAsync(Guid identityId, IdentityLaunchSettings settings, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteAsync(Guid identityId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<string?> GetAppSettingAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(StoredValue);

        public Task SetAppSettingAsync(string key, string value, CancellationToken ct = default)
        {
            WriteCount++;
            StoredValue = value;
            return Task.CompletedTask;
        }
    }

    private FakeDesktopSettingsRepository _repo = null!;
    private TransferDismissalService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _repo = new FakeDesktopSettingsRepository();
        _service = new TransferDismissalService(_repo);
    }

    [Test]
    public async Task Dismiss_PersistsIdAndSurvivesNewInstance()
    {
        var id = TransferSessionId.New();
        await _service.DismissAsync(id);

        // A fresh instance over the same store simulates an app restart.
        var reloaded = new TransferDismissalService(_repo);
        var restored = await reloaded.GetDismissedAsync();
        restored.Should().Contain(id);
    }

    [Test]
    public async Task GetDismissed_ToleratesCorruptPersistedEntries()
    {
        var valid = TransferSessionId.New();
        _repo.StoredValue = $"not-a-guid,{valid.Value},,still-bad";

        var restored = await _service.GetDismissedAsync();
        restored.Should().ContainSingle().Which.Should().Be(valid);
    }

    [Test]
    public async Task DismissMany_SingleAtomicWrite()
    {
        var ids = new[] { TransferSessionId.New(), TransferSessionId.New(), TransferSessionId.New() };

        await _service.DismissManyAsync(ids);

        _repo.WriteCount.Should().Be(1);
        var restored = await _service.GetDismissedAsync();
        restored.Should().BeEquivalentTo(ids);
    }

    [Test]
    public async Task Prune_DropsAbsentIds_KeepsLiveOnesFromOtherChannels()
    {
        var fromThisChannel = TransferSessionId.New();
        var fromAnotherChannel = TransferSessionId.New();
        await _service.DismissManyAsync(new[] { fromThisChannel, fromAnotherChannel });

        // Only the other channel's session is still live; this channel's is gone.
        await _service.PruneAsync(new[] { fromAnotherChannel });

        var restored = await _service.GetDismissedAsync();
        restored.Should().Contain(fromAnotherChannel).And.NotContain(fromThisChannel);
    }

    [Test]
    public async Task GetDismissed_EmptyStore_ReturnsEmptySet()
    {
        var restored = await _service.GetDismissedAsync();
        restored.Should().BeEmpty();
        _repo.WriteCount.Should().Be(0);
    }
}
