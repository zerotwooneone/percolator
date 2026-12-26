namespace Percolator.Application.Delivery;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

public sealed class RelayLinkWorkflow : IRelayLinkWorkflow
{
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayMailboxProvisioner _provisioner;

    public RelayLinkWorkflow(
        IRelayDirectory relayDirectory,
        IRelayMailboxProvisioner provisioner)
    {
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _provisioner = provisioner ?? throw new ArgumentNullException(nameof(provisioner));
    }

    public async Task<DomainResult<RelayDirectoryEntry>> LinkAndBootstrapRemoteRelayAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        RelayEndpoint endpoint,
        uint initialOneTimePreKeyCount = 20u,
        CancellationToken ct = default)
    {
        var existing = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(e => e.Endpoint == endpoint);

        IdentityKey relaySigningKey;
        if (existing != null && existing.RelaySigningPublicKey != null)
        {
            relaySigningKey = existing.RelaySigningPublicKey;
        }
        else
        {
            var probe = await _provisioner.ProbeRelayIdentityAsync(endpoint, ct).ConfigureAwait(false);
            if (probe.IsFailure)
            {
                return DomainResult<RelayDirectoryEntry>.Failure(probe.Error!);
            }

            var reg = await _relayDirectory
                .RegisterRemoteRelayAsync(endpoint, probe.Value!, ct: ct)
                .ConfigureAwait(false);
            if (reg.IsFailure)
            {
                return DomainResult<RelayDirectoryEntry>.Failure(reg.Error!);
            }

            relaySigningKey = probe.Value!;
        }

        var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relaySigningKey);

        var link = await _relayDirectory
            .LinkIdentityAsync(relayIdentityId, ownerId, deviceId, ct: ct)
            .ConfigureAwait(false);
        if (link.IsFailure)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(link.Error!);
        }

        var provision = await _relayDirectory
            .EnsureMailboxProvisionedAsync(relayIdentityId, ownerId, deviceId, ct)
            .ConfigureAwait(false);
        if (provision.IsFailure)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(provision.Error!);
        }

        var tokensResult = await _relayDirectory
            .GetMailboxTokensAsync(ownerId, deviceId, relayIdentityId, ct)
            .ConfigureAwait(false);
        if (tokensResult.IsFailure)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(tokensResult.Error!);
        }

        var published = await _provisioner
            .PublishPreKeyBundleAsync(
                ownerId,
                deviceId,
                endpoint,
                tokensResult.Value!,
                initialOneTimePreKeyCount,
                initialOneTimePreKeyCount,
                ct)
            .ConfigureAwait(false);
        if (published.IsFailure)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(published.Error!);
        }

        var entry = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(e => e.RelayIdentityId == relayIdentityId);
        if (entry == null)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(new DomainError(
                "RELAY_NOT_FOUND", $"Relay '{relayIdentityId.Value}' is not in the directory after linking."));
        }

        return DomainResult<RelayDirectoryEntry>.Success(entry);
    }
}
