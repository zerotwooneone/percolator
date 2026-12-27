// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Desktop.Common.Threading;
using Percolator.Domain.Identities;

/// <summary>
/// Default <see cref="IIntroductionQueryService"/> — resolves the scoped vault repository
/// per call so the singleton holds no store or repository reference.
/// </summary>
public sealed class IntroductionQueryService : IIntroductionQueryService
{
    private readonly IServiceScopeFactory _scopeFactory;

    public IntroductionQueryService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public async Task<IReadOnlyList<PeerIntroductionConsent>> GetPendingInboundRequestsAsync(
        PublicIdentityId localIdentityId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider
                .GetRequiredService<IPeerIntroductionConsentRepository>()
                .GetPendingInboundRequestsAsync(localIdentityId, t), ct)
            .ConfigureAwait(false);
    }
}
