using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// In-memory identity key store. Clones key material on read and write so tests verify
/// byte-level round-trips instead of accidental reference identity.
/// </summary>
public sealed class InMemoryLocalIdentityKeyStore : ILocalIdentityKeyStore
{
    private readonly Dictionary<PublicIdentityId, (byte[] Priv, byte[] Pub, byte[] Profile)> _keys = new();

    public Task<EphemeralPrivateKey?> GetIdentityPrivateKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        if (!_keys.TryGetValue(identityId, out var entry) || entry.Priv.Length == 0)
        {
            return Task.FromResult<EphemeralPrivateKey?>(null);
        }

        return Task.FromResult<EphemeralPrivateKey?>(EphemeralPrivateKey.FromSpan(entry.Priv));
    }

    public Task<IdentityKey?> GetIdentityPublicKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        if (!_keys.TryGetValue(identityId, out var entry) || entry.Pub.Length != 32)
        {
            return Task.FromResult<IdentityKey?>(null);
        }

        return Task.FromResult<IdentityKey?>(IdentityKey.FromSpan(entry.Pub));
    }

    public Task<ProfileKey?> GetProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        if (!_keys.TryGetValue(identityId, out var entry) || entry.Profile.Length != 32)
        {
            return Task.FromResult<ProfileKey?>(null);
        }

        return Task.FromResult<ProfileKey?>(ProfileKey.FromSpan(entry.Profile));
    }

    public Task SaveIdentityKeysAsync(
        PublicIdentityId identityId,
        EphemeralPrivateKey privateKey,
        IdentityKey publicKey,
        ProfileKey profileKey,
        CancellationToken ct = default)
    {
        _keys[identityId] = (privateKey.Span.ToArray(), publicKey.Span.ToArray(), profileKey.Span.ToArray());
        return Task.CompletedTask;
    }

    public Task<ProfileKey> RotateProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        if (!_keys.TryGetValue(identityId, out var entry))
        {
            throw new InvalidOperationException($"No identity keys stored for '{identityId.Value}'.");
        }

        var rotated = ProfileKey.Generate();
        _keys[identityId] = (entry.Priv, entry.Pub, rotated.Span.ToArray());
        return Task.FromResult(ProfileKey.FromSpan(rotated.Span));
    }

    public Task DeleteIdentityKeysAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        _keys.Remove(identityId);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Recording chat service fake: captures dispatched <see cref="ShareProfileCapabilityCommand"/>s.
/// All other members throw so accidental coverage is loud.
/// </summary>
public sealed class RecordingChatService : IChatService
{
    public List<ShareProfileCapabilityCommand> ShareProfileCommands { get; } = new();

    public ValueTask<DomainResult> ShareProfileCapabilityAsync(ShareProfileCapabilityCommand command, CancellationToken ct = default)
    {
        ShareProfileCommands.Add(command);
        return ValueTask.FromResult(DomainResult.Success());
    }

    public ValueTask<DomainResult<PayloadId>> SendMessageAsync(SendMessageCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> EditMessageAsync(EditMessageCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> DeleteMessageAsync(DeleteMessageCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> AddReactionAsync(AddReactionCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> RemoveReactionAsync(RemoveReactionCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> MarkAsReadAsync(MarkAsReadCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> SetDisappearingTimerAsync(ChannelId channelId, uint? timerSeconds, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult<IntroductionConsentId>> RequestIntroductionConsentAsync(RequestIntroductionConsentCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> RespondToIntroductionConsentAsync(RespondToIntroductionConsentCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> ForwardIntroductionCardAsync(ForwardIntroductionCardCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();

    public ValueTask<DomainResult> AcceptPeerIntroductionCardAsync(AcceptPeerIntroductionCardCommand command, CancellationToken ct = default)
        => throw new NotImplementedException();
}
