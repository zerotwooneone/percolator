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

/// <summary><c>init --out &lt;dir&gt;</c> — generate key material + print the derived identity.</summary>
internal sealed record InitCliVerb(WritableDirectoryPath OutputDirectory) : CliVerb;

/// <summary><c>identity</c> — derive + print the relay identity from the mounted public key.</summary>
internal sealed record IdentityCliVerb : CliVerb;

/// <summary><c>migrate</c> — apply pending schema migrations then exit.</summary>
internal sealed record MigrateCliVerb : CliVerb;

/// <summary><c>healthcheck</c> — TCP-connect the transport listener; exit 0 when accepting.</summary>
internal sealed record HealthcheckCliVerb : CliVerb;
