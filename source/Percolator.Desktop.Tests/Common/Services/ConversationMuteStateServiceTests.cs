// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

namespace Percolator.Desktop.Tests.Common.Services;

[TestFixture]
public sealed class ConversationMuteStateServiceTests
{
    private Mock<IDesktopSettingsRepository> _settings = null!;
    private ConversationMuteStateService _service = null!;
    private List<ConversationMuteChanged> _observed = null!;

    [SetUp]
    public void SetUp()
    {
        _settings = new Mock<IDesktopSettingsRepository>();
        _service = new ConversationMuteStateService(
            _settings.Object, NullLogger<ConversationMuteStateService>.Instance);
        _observed = new List<ConversationMuteChanged>();
        _service.ConversationMuteChanged.Subscribe(_observed.Add);
    }

    [Test]
    public async Task SetMuteAsync_PublishesChangedAfterPersist()
    {
        var ownerId = PublicIdentityId.New();
        var channelId = ChannelId.New();
        var now = DateTimeOffset.UtcNow;
        var persisted = (string?)null;
        _settings
            .Setup(s => s.SetAppSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, v, _) =>
            {
                persisted = v;
                // The publish must happen only after the write lands.
                _observed.Should().BeEmpty();
            })
            .Returns(Task.CompletedTask);

        await _service.SetMuteAsync(ownerId, channelId, MuteDurationPreset.Always, now);

        var evt = _observed.Should().ContainSingle().Subject;
        evt.OwnerId.Should().Be(ownerId);
        evt.ChannelId.Should().Be(channelId);
        evt.State.Should().BeOfType<ConversationMuteState.Always>();
        persisted.Should().Be("ALWAYS");
    }

    [Test]
    public async Task SetMuteAsync_Off_PublishesOffState()
    {
        var ownerId = PublicIdentityId.New();
        var channelId = ChannelId.New();

        await _service.SetMuteAsync(ownerId, channelId, MuteDurationPreset.Off, DateTimeOffset.UtcNow);

        _observed.Should().ContainSingle().Which.State
            .Should().BeOfType<ConversationMuteState.Off>();
    }
}
