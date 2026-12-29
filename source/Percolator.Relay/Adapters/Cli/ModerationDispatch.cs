using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Cli;

/// <summary>
/// Maps the admin <see cref="CliVerb"/> records onto the matching
/// <see cref="IExchangeRegistrationModerationService"/> call (§2.3) — a
/// three-arm dispatch on <see cref="ModerationDecision"/>, adapter code, not a
/// wrapping use case. The service's results are returned verbatim; nothing is
/// wrapped, translated, or re-coded here.
/// </summary>
internal sealed class ModerationDispatch
{
    private readonly IExchangeRegistrationModerationService _service;

    public ModerationDispatch(IExchangeRegistrationModerationService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    /// <summary><c>admin registrations list</c> → pending registrations for the relay.</summary>
    public Task<IReadOnlyList<PendingMailboxRegistration>> DispatchAsync(
        ListRegistrationsCliVerb verb,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(verb);
        return _service.GetPendingRegistrationsAsync(relayIdentityId, ct);
    }

    /// <summary><c>admin registrations approve|reject|block &lt;id&gt;</c> → the matching decide call.</summary>
    public Task<DomainResult> DispatchAsync(
        DecideRegistrationCliVerb verb,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(verb);
        return verb.Decision switch
        {
            ModerationDecision.Approve => _service.ApproveAsync(relayIdentityId, verb.Applicant, ct),
            ModerationDecision.Reject => _service.RejectAsync(relayIdentityId, verb.Applicant, ct),
            ModerationDecision.Block => _service.BlockAsync(relayIdentityId, verb.Applicant, ct),
            _ => throw new UnreachableException($"Unhandled {nameof(ModerationDecision)} '{verb.Decision}'."),
        };
    }
}
