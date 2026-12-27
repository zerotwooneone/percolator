// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Desktop.Common.Threading;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

/// <summary>
/// Default <see cref="IPeerProfileActionService"/> — resolves the scoped query service
/// and consent workflow per call; the singleton itself holds no scoped reference.
/// </summary>
public sealed class PeerProfileActionService : IPeerProfileActionService
{
    private readonly IServiceScopeFactory _scopeFactory;

    public PeerProfileActionService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public async Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetProfilesAsync(
        PublicIdentityId ownerIdentityId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider
                .GetRequiredService<IPeerProfileQueryService>()
                .GetProfilesAsync(ownerIdentityId, peerIds, t), ct)
            .ConfigureAwait(false);
    }

    public async Task<(bool RequiresConsent, string? UntrustedEndpointUri)> CheckUntrustedAvatarStatusAsync(
        PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider
                .GetRequiredService<IPeerProfileQueryService>()
                .CheckUntrustedAvatarStatusAsync(ownerIdentityId, peerId, t), ct)
            .ConfigureAwait(false);
    }

    public async Task<DomainResult> FetchConsentedUntrustedAvatarAsync(
        PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider
                .GetRequiredService<IProfileSyncWorkflow>()
                .FetchConsentedUntrustedAvatarAsync(ownerIdentityId, peerId, t).AsTask(), ct)
            .ConfigureAwait(false);
    }
}
