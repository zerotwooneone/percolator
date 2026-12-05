using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized native <c>libsignal</c> <c>SenderKeyRecord</c> for encrypted SQLite persistence.
/// Rehydrated via <c>SignalCrypto.DeserializeSenderKeyRecord</c>.
/// </summary>
[ByteArray(minLength: 1, maxLength: 8192)]
public sealed partial record SenderKeyRecordBytes;
