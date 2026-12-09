using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized zkgroup <c>GroupSendEndorsementsResponse</c> issued by the relay over the group's
/// member UUID ciphertexts. Size scales with member count. Clients verify and extract individual
/// <see cref="GroupSendEndorsementBytes"/> from it via the ZK proof engine.
/// </summary>
[ByteArray(minLength: 1, maxLength: 1_048_576)]
public sealed partial record GroupSendEndorsementsResponseBytes;
