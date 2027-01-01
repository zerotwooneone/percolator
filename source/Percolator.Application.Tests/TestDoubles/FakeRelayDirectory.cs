namespace Percolator.Application.Tests.TestDoubles;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public sealed class FakeRelayDirectory : IRelayDirectory
{
    public List<RelayDirectoryEntry> Entries { get; } = new();
    public int TokenCalls { get; private set; }

    public void AddEntry(RelayDirectoryEntry entry)
    {
        lock (Entries) { Entries.Add(entry); }
    }

    public void ClearEntries()
    {
        lock (Entries) { Entries.Clear(); }
    }

    public Task<IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default)
    {
        lock (Entries)
        {
            IReadOnlyList<RelayDirectoryEntry> snapshot = Entries.ToList();
            return Task.FromResult(snapshot);
        }
    }

    public Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(
        PublicIdentityId ownerIdentityId, DeviceId deviceId, PublicIdentityId relayIdentityId, CancellationToken ct = default)
    {
        TokenCalls++;
        var tokens = new MailboxTokenTriad(
            ownerIdentityId,
            deviceId,
            DeliveryToken.FromBytesOwned(RandomNumberGenerator.GetBytes(16)),
            DrainToken.GenerateRandom(),
            new RegistrationId(1u));
        return Task.FromResult(DomainResult<MailboxTokenTriad>.Success(tokens));
    }

    public Task<DomainResult> EnsureMailboxProvisionedAsync(
        PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default)
    {
        return Task.FromResult(DomainResult.Success());
    }

    public Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(
        string displayName, RelayEndpoint endpoint,
        IEnumerable<PublicIdentityId> initialLinkedOwnerIds, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(
        RelayEndpoint endpoint, IdentityKey relaySigningPublicKey, CertificatePin? pinnedCertificate = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<DomainResult<RelayMailboxBinding>> LinkIdentityAsync(
        PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId,
        DrainToken? drainToken = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<DomainResult> UnlinkIdentityAsync(
        PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<DomainResult> SetMailboxBindingStatusAsync(
        PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, RelayBindingStatus status,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<DomainResult> ProvisionLinkedMailboxesAsync(
        PublicIdentityId ownerIdentityId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<DomainResult> UpdateLocalRelayHostEndpointAsync(
        PublicIdentityId relayIdentityId, RelayEndpoint endpoint, CancellationToken ct = default) =>
        throw new NotSupportedException();
}
