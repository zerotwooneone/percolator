namespace Percolator.Infrastructure.Tests.Persistence.Workflows;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Session.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using DeviceId = Percolator.Domain.Identities.ValueObjects.DeviceId;

internal sealed class FixedTimeProvider : IDateTimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
}

/// <summary>Returns no key material, so PoP-signature paths are skipped.</summary>
internal sealed class EmptyIdentityKeyStore : ILocalIdentityKeyStore
{
    public Task<EphemeralPrivateKey?> GetIdentityPrivateKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
        => Task.FromResult<EphemeralPrivateKey?>(null);
    public Task<IdentityKey?> GetIdentityPublicKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
        => Task.FromResult<IdentityKey?>(null);
    public Task<ProfileKey?> GetProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
        => Task.FromResult<ProfileKey?>(null);
    public Task SaveIdentityKeysAsync(PublicIdentityId identityId, EphemeralPrivateKey privateKey, IdentityKey publicKey, ProfileKey profileKey, CancellationToken ct = default)
        => Task.CompletedTask;
    public Task<ProfileKey> RotateProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
        => throw new NotImplementedException();
    public Task DeleteIdentityKeysAsync(PublicIdentityId identityId, CancellationToken ct = default)
        => Task.CompletedTask;
}

internal sealed class RecordingActiveIdentitySet : IActiveIdentitySet
{
    private readonly List<PublicIdentityId> _current = new();
    public IReadOnlyCollection<PublicIdentityId> Current => _current;
    public List<PublicIdentityId> Removed { get; } = new();

    public bool Contains(PublicIdentityId identityId) => _current.Contains(identityId);
    public bool Add(PublicIdentityId identityId) { _current.Add(identityId); return true; }
    public bool Remove(PublicIdentityId identityId) { Removed.Add(identityId); return _current.Remove(identityId); }

    public ValueTask<bool> AddAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        _current.Add(identityId);
        return ValueTask.FromResult(true);
    }

    public ValueTask<bool> RemoveAsync(PublicIdentityId identityId, CancellationToken ct = default)
    {
        Removed.Add(identityId);
        return ValueTask.FromResult(_current.Remove(identityId));
    }
}

internal sealed class RecordingRelayDirectory : IRelayDirectory
{
    private readonly List<RelayDirectoryEntry> _entries;

    public RecordingRelayDirectory(params RelayDirectoryEntry[] entries)
        => _entries = entries
            .Select(e => e with { LinkedOwnerIdentityIds = e.LinkedOwnerIdentityIds.ToList() })
            .ToList();

    public MailboxTokenTriad? Tokens { get; set; }
    public List<(PublicIdentityId RelayId, PublicIdentityId OwnerId, DeviceId DeviceId)> Unlinked { get; } = new();

    public Task<IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RelayDirectoryEntry>>(_entries);

    public Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(PublicIdentityId ownerIdentityId, DeviceId deviceId, PublicIdentityId relayIdentityId, CancellationToken ct = default)
        => Task.FromResult(Tokens is null
            ? DomainResult<MailboxTokenTriad>.Failure(new DomainError("NOT_LINKED", "Not linked"))
            : DomainResult<MailboxTokenTriad>.Success(Tokens));

    public Task<DomainResult> UnlinkIdentityAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default)
    {
        Unlinked.Add((relayIdentityId, ownerIdentityId, deviceId));
        foreach (var entry in _entries.Where(e => e.RelayIdentityId == relayIdentityId))
        {
            ((List<PublicIdentityId>)entry.LinkedOwnerIdentityIds).Remove(ownerIdentityId);
        }
        return Task.FromResult(DomainResult.Success());
    }

    public Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(string displayName, RelayEndpoint endpoint, IEnumerable<PublicIdentityId> initialLinkedOwnerIds, CancellationToken ct = default)
        => throw new NotImplementedException();
    public Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(RelayEndpoint endpoint, IdentityKey relaySigningPublicKey, CertificatePin? pinnedCertificate = null, CancellationToken ct = default)
        => throw new NotImplementedException();
    public Task<DomainResult<RelayMailboxBinding>> LinkIdentityAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, DrainToken? drainToken = null, CancellationToken ct = default)
        => throw new NotImplementedException();
    public Task<DomainResult> SetMailboxBindingStatusAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, RelayBindingStatus status, CancellationToken ct = default)
        => Task.FromResult(DomainResult.Success());
    public Task<DomainResult> EnsureMailboxProvisionedAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default)
        => Task.FromResult(DomainResult.Success());
    public Task<DomainResult> ProvisionLinkedMailboxesAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default)
        => Task.FromResult(DomainResult.Success());
}

internal sealed class RecordingRelayAccountManagementClient : IRelayAccountManagementClient
{
    public List<(RelayEndpoint Endpoint, RelayDeviceAccountId Account)> DeletedAccounts { get; } = new();
    public DomainResult DeleteAccountResult { get; set; } = DomainResult.Success();

    public Task<DomainResult> DeleteAccountAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId primaryAccount,
        DrainToken primaryDrainToken,
        ulong unixTimestampSeconds,
        ReadOnlyMemory<byte> ikProofSignature64,
        CancellationToken ct = default)
    {
        DeletedAccounts.Add((endpoint, primaryAccount));
        return Task.FromResult(DeleteAccountResult);
    }

    public Task<DomainResult<string>> GetDeviceProvisioningCodeAsync(RelayEndpoint endpoint, RelayDeviceAccountId primaryAccount, DrainToken primaryDrainToken, CancellationToken ct = default)
        => throw new NotImplementedException();
    public Task<DomainResult> LinkDeviceAsync(RelayEndpoint endpoint, PublicIdentityId ownerId, string provisioningCode, DeviceId newDeviceId, RegistrationId newRegistrationId, DrainToken newDrainToken, CancellationToken ct = default)
        => throw new NotImplementedException();
    public Task<DomainResult> UnlinkDeviceAsync(RelayEndpoint endpoint, RelayDeviceAccountId callerAccount, DrainToken callerDrainToken, DeviceId targetDeviceId, CancellationToken ct = default)
        => throw new NotImplementedException();
    public Task<DomainResult<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>>> ListDevicesAsync(RelayEndpoint endpoint, RelayDeviceAccountId callerAccount, DrainToken callerDrainToken, CancellationToken ct = default)
        => throw new NotImplementedException();
}

internal sealed class StubPeerProfileQueryService : IPeerProfileQueryService
{
    public Task<PeerProfileReadModel?> GetProfileAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
        => Task.FromResult<PeerProfileReadModel?>(null);
    public Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetProfilesAsync(PublicIdentityId ownerIdentityId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>>(new Dictionary<PublicIdentityId, PeerProfileReadModel>());
    public Task<byte[]?> GetAvatarAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
        => Task.FromResult<byte[]?>(null);
    public Task<(bool RequiresConsent, string? UntrustedEndpointUri)> CheckUntrustedAvatarStatusAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
        => Task.FromResult((false, (string?)null));
}
