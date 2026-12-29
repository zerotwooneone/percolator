using Percolator.Domain.Identities;

namespace Percolator.Relay.Domain;

/// <summary>
/// Closed discriminated set of top-level CLI verbs (§2.1). Mutually exclusive
/// modes are separate record types — never paired nullable fields.
/// </summary>
internal abstract record CliVerb;

/// <summary>Default verb: boot the full relay host.</summary>
internal sealed record ServeCliVerb : CliVerb;

/// <summary><c>admin registrations list</c> — carries no decision or applicant.</summary>
internal sealed record ListRegistrationsCliVerb : CliVerb;

/// <summary><c>admin registrations approve|reject|block &lt;applicant&gt;</c>.</summary>
internal sealed record DecideRegistrationCliVerb(ModerationDecision Decision, PublicIdentityId Applicant) : CliVerb;
