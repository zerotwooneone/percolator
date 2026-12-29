using System;
using System.Globalization;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Cli;

/// <summary>
/// Parses the host's argv into the closed <see cref="CliVerb"/> set (§2.4):
/// <c>[]</c>/<c>serve</c> → <see cref="ServeCliVerb"/>;
/// <c>admin registrations list</c> → <see cref="ListRegistrationsCliVerb"/>;
/// <c>admin registrations approve|reject|block &lt;applicant-id&gt;</c> →
/// <see cref="DecideRegistrationCliVerb"/>. Every other argv shape is a
/// <see cref="RelayHostErrorCodes.UsageError"/> failure — never a null or a
/// silently-defaulted verb.
/// </summary>
internal static class CliVerbParser
{
    public static DomainResult<CliVerb> Parse(string[] argv)
    {
        ArgumentNullException.ThrowIfNull(argv);

        if (argv.Length == 0 || argv is ["serve"])
        {
            return DomainResult<CliVerb>.Success(new ServeCliVerb());
        }

        if (argv is ["identity"])
        {
            return DomainResult<CliVerb>.Success(new IdentityCliVerb());
        }

        if (argv is ["migrate"])
        {
            return DomainResult<CliVerb>.Success(new MigrateCliVerb());
        }

        if (argv is ["healthcheck"])
        {
            return DomainResult<CliVerb>.Success(new HealthcheckCliVerb());
        }

        if (argv is ["init", "--out", var outDir])
        {
            var dir = WritableDirectoryPath.Create(outDir);
            return dir.IsFailure
                ? DomainResult<CliVerb>.Failure(dir.Error)
                : DomainResult<CliVerb>.Success(new InitCliVerb(dir.Value));
        }

        if (argv.Length > 0 && argv[0] == "init")
        {
            return UsageError("'init' expects 'init --out <absolute-dir>'.");
        }

        if (argv is not ["admin", "registrations", ..])
        {
            return UsageError($"Unknown verb '{string.Join(' ', argv)}'. Expected 'serve', 'init --out <dir>', 'identity', 'migrate', 'healthcheck', or 'admin registrations <list|approve|reject|block>'.");
        }

        if (argv is ["admin", "registrations", "list"])
        {
            return DomainResult<CliVerb>.Success(new ListRegistrationsCliVerb());
        }

        if (argv.Length != 4)
        {
            return UsageError("'admin registrations' expects 'list' or 'approve|reject|block <applicant-identity-id>'.");
        }

        ModerationDecision? decision = argv[2] switch
        {
            "approve" => ModerationDecision.Approve,
            "reject" => ModerationDecision.Reject,
            "block" => ModerationDecision.Block,
            _ => null,
        };

        if (decision is null)
        {
            return UsageError($"Unknown registrations decision '{argv[2]}'. Expected approve, reject, or block.");
        }

        if (!PublicIdentityId.TryParse(argv[3], CultureInfo.InvariantCulture, out var applicant) || !applicant.IsValid)
        {
            return UsageError($"'{argv[3]}' is not a valid applicant identity id.");
        }

        return DomainResult<CliVerb>.Success(new DecideRegistrationCliVerb(decision.Value, applicant));
    }

    private static DomainResult<CliVerb> UsageError(string description) =>
        DomainResult<CliVerb>.Failure(new DomainError(RelayHostErrorCodes.UsageError, description));
}
