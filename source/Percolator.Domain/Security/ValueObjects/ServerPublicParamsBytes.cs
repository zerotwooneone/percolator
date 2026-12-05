using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized Signal Groups V2 (zkgroup) <c>ServerPublicParams</c>, shared by the Relay
/// with clients so they can receive credentials and generate presentations.
/// </summary>
[ByteArray(minLength: 1, maxLength: 1000)]
public sealed partial record ServerPublicParamsBytes;
