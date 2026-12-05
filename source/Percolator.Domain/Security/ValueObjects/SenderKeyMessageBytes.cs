using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized native <c>libsignal</c> <c>SenderKeyMessage</c> (an encrypted group message
/// produced by <c>GroupCipher</c>).
/// </summary>
[ByteArray(minLength: 1, maxLength: 65536)]
public sealed partial record SenderKeyMessageBytes;
