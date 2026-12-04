using Google.Protobuf;
using Percolator.Application.Groups.Wire;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Application.Groups;

/// <summary>
/// Client-side protobuf serialization of group change actions. The actions document is relay
/// bookkeeping only: it carries the mutation kind and base revision so the relay can
/// validate ordering and counter-sign the change. It must NEVER carry plaintext member
/// identities, roles, or titles — the blind relay learns nothing about group contents
/// (Groups V2 zero-knowledge requirement). Membership and title truth is reconciled by
/// members exclusively from the encrypted roster blob.
/// </summary>
public static class GroupChangeActionsCodec
{
    public sealed record ActionsDocument(
        int MutationKind,
        uint BaseRevision);

    public static GroupChangeActionsBytes Serialize(
        GroupLedgerMutationKind kind,
        uint baseRevision)
    {
        var actions = new Wire.GroupChangeActions
        {
            MutationKind = (int)kind,
            BaseRevision = baseRevision
        };

        return GroupChangeActionsBytes.FromSpan(actions.ToByteArray());
    }

    public static DomainResult<ActionsDocument> Deserialize(GroupChangeActionsBytes actions)
    {
        ArgumentNullException.ThrowIfNull(actions);

        try
        {
            var wire = Wire.GroupChangeActions.Parser.ParseFrom(actions.Span);
            return DomainResult<ActionsDocument>.Success(
                new ActionsDocument(wire.MutationKind, wire.BaseRevision));
        }
        catch (Exception ex)
        {
            return DomainResult<ActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", $"Failed to decode group change actions: {ex.Message}"));
        }
    }
}
