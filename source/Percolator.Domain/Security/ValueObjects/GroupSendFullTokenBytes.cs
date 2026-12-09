using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized zkgroup <c>GroupSendFullToken</c> presented to the relay on
/// <c>SendMultiRecipientMessage</c> and group-member <c>FetchPreKeyBundleAnonymous</c>,
/// authorizing dispatch to exactly the endorsed recipient ACI set.
/// </summary>
[ByteArray(minLength: 1, maxLength: 1_048_576)]
public sealed partial record GroupSendFullTokenBytes;
