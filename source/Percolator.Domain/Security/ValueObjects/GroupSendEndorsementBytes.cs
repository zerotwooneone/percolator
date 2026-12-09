using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized zkgroup <c>GroupSendEndorsement</c> for a single member, or the order-independent
/// combination of several members' endorsements. Combined endorsements are converted into a
/// <see cref="GroupSendFullTokenBytes"/> authorizing multi-recipient sealed dispatch.
/// </summary>
[ByteArray(minLength: 1, maxLength: 1_048_576)]
public sealed partial record GroupSendEndorsementBytes;
