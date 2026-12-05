using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized native <c>libsignal</c> <c>SenderKeyDistributionMessage</c> transmitted to group
/// members so they can decrypt the sender's group messages.
/// </summary>
[ByteArray(minLength: 1, maxLength: 1024)]
public sealed partial record SenderKeyDistributionMessageBytes;
