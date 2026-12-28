namespace Percolator.Infrastructure.Transport.Workers;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Percolator.Apps.Chat.Features.GroupInvitations;

/// <summary>
/// Periodically flips expired pending group invitations to <c>Expired</c> so acceptance
/// is blocked once the invitation TTL lapses (session-flow §7.2). Expired records are
/// retained for audit until purged by retention policy.
/// </summary>
public sealed class GroupInvitationExpiryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _interval;

    public GroupInvitationExpiryWorker(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        TimeSpan? interval = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _interval = interval ?? TimeSpan.FromMinutes(5);
    }

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IGroupInvitationRepository>();

        var nowMs = (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var pending = await repository.GetAllPendingAsync(null, ct).ConfigureAwait(false);

        var expiredCount = 0;
        foreach (var invitation in pending)
        {
            if (invitation.CheckExpiration(nowMs))
            {
                await repository.UpdateAsync(invitation, ct).ConfigureAwait(false);
                expiredCount++;
            }
        }

        return expiredCount;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(_interval, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), _timeProvider, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }
}
