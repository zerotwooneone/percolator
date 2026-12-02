using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Opaque serialized <c>GroupChange.Actions</c> protobuf bytes for a group mutation,
/// fanned out to active members so they can apply the same change locally.
/// </summary>
[ByteArray(minLength: 1, maxLength: 8192)]
public sealed partial record GroupChangeActionsBytes;
