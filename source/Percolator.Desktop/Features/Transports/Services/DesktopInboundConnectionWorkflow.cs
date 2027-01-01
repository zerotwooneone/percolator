namespace Percolator.Desktop.Features.Transports.Services;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

/// <summary>
/// Singleton facade for <see cref="IInboundConnectionWorkflow"/> in the Desktop session container.
/// Executes workflow operations within an isolated service scope to prevent captive-dependency leaks
/// when called from singleton UI state services or root-level consumers.
/// </summary>
public sealed class DesktopInboundConnectionWorkflow : IInboundConnectionWorkflow
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DesktopInboundConnectionWorkflow> _logger;

    public DesktopInboundConnectionWorkflow(
        IServiceScopeFactory scopeFactory,
        ILogger<DesktopInboundConnectionWorkflow> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DomainResult<bool>> AcceptRequestAsync(
        PublicIdentityId personaId,
        PublicIdentityId requesterId,
        CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var inner = scope.ServiceProvider.GetRequiredService<InboundConnectionWorkflow>();
        var result = await inner.AcceptRequestAsync(personaId, requesterId, ct).ConfigureAwait(false);
        if (result is not { IsSuccess: true, Value: true })
        {
            return result;
        }

        // Desktop policy: stamp the 4-week maximum on the now-active channel and notify
        // the initiator via ExpirationTimerUpdateDto. ChatService persists locally before
        // sending, so a send failure still leaves the timer applied (non-fatal here).
        var channels = await scope.ServiceProvider.GetRequiredService<IChannelRepository>()
            .GetDirectChannelsByPeerAsync(personaId, requesterId, ct).ConfigureAwait(false);
        var channel = channels
            .Where(c => c.Status == DirectChannelStatus.Active)
            .OrderByDescending(c => c.LastActivityUtc)
            .FirstOrDefault();
        if (channel is null)
        {
            return result;
        }

        var timerResult = await scope.ServiceProvider.GetRequiredService<IChatService>()
            .SetDisappearingTimerAsync(channel.Id, DisappearingMessageTimerRules.MaxTimerSeconds, ct)
            .ConfigureAwait(false);
        if (timerResult.IsFailure)
        {
            _logger.LogWarning(
                "Default disappearing timer could not be sent for channel {ChannelId}: {Error}",
                channel.Id, timerResult.Error.Description);
        }

        return result;
    }

    public async Task<DomainResult<bool>> RejectRequestAsync(
        PublicIdentityId personaId,
        PublicIdentityId requesterId,
        CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var inner = scope.ServiceProvider.GetRequiredService<InboundConnectionWorkflow>();
        return await inner.RejectRequestAsync(personaId, requesterId, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult<bool>> BlockRequestAsync(
        PublicIdentityId personaId,
        PublicIdentityId requesterId,
        CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var inner = scope.ServiceProvider.GetRequiredService<InboundConnectionWorkflow>();
        return await inner.BlockRequestAsync(personaId, requesterId, ct).ConfigureAwait(false);
    }
}
