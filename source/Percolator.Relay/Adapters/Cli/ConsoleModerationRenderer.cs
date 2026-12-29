using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;

namespace Percolator.Relay.Adapters.Cli;

/// <summary>
/// Renders <see cref="PendingMailboxRegistration"/> public fields to stdout and
/// <see cref="DomainError"/> outcomes to stderr (§2.4). Pure presentation — the
/// stdout line shape is part of the operator-facing CLI contract (§0.1), so the
/// rendering is one record per line in stable key=value form.
/// </summary>
internal sealed class ConsoleModerationRenderer
{
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;

    public ConsoleModerationRenderer(TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        _stdout = stdout;
        _stderr = stderr;
    }

    /// <summary>One line per pending registration; an empty list writes nothing.</summary>
    public void RenderPendingRegistrations(IReadOnlyList<PendingMailboxRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);

        foreach (var registration in registrations)
        {
            _stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"applicant={registration.ApplicantIdentityId} status={registration.Status} requested={registration.RequestedAtUtc:O} decided={DecidedAt(registration)} relay={registration.RelayIdentityId}"));
        }
    }

    /// <summary>One stable <c>key=value</c> line on stdout (init/identity output contract).</summary>
    public void RenderKeyValue(string key, object value)
    {
        ArgumentNullException.ThrowIfNull(key);
        _stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{key}={value}"));
    }

    /// <summary>Errors go to stderr so stdout stays machine-parseable.</summary>
    public void RenderError(DomainError error)
    {
        _stderr.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"error={error.Code} {error.Description}"));
    }

    private static string DecidedAt(PendingMailboxRegistration registration) =>
        registration.DecidedAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? "-";
}
