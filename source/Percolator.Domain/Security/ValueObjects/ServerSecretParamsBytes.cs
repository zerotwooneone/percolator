using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized Signal Groups V2 (zkgroup) <c>ServerSecretParams</c>, generated once per Relay
/// and persisted in the Relay's encrypted database. Never leaves the Relay.
/// </summary>
[ByteArray(minLength: 1, maxLength: 1000)]
public sealed partial record ServerSecretParamsBytes;
