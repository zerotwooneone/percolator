using System.Text.Json;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Groups;

/// <summary>
/// Client-side serialization of group change actions. The actions document is transmitted
/// in cleartext (it carries no roster contents — only the mutation kind and target) and is
/// counter-signed by the relay into <see cref="SignedGroupChangeBytes"/> on commit.
/// </summary>
public static class GroupChangeActionsCodec
{
    public sealed record ActionsDocument(
        int MutationKind,
        Guid? TargetMemberId,
        int? Role,
        string? NewTitle,
        uint BaseRevision);

    public static GroupChangeActionsBytes Serialize(
        GroupLedgerMutationKind kind,
        PublicIdentityId? targetMemberId,
        int? role,
        string? newTitle,
        uint baseRevision)
    {
        var document = new ActionsDocument(
            (int)kind,
            targetMemberId?.Value,
            role,
            newTitle,
            baseRevision);

        return GroupChangeActionsBytes.FromSpan(JsonSerializer.SerializeToUtf8Bytes(document));
    }

    public static DomainResult<ActionsDocument> Deserialize(GroupChangeActionsBytes actions)
    {
        ArgumentNullException.ThrowIfNull(actions);

        try
        {
            var document = JsonSerializer.Deserialize<ActionsDocument>(actions.Span);
            if (document is null)
            {
                return DomainResult<ActionsDocument>.Failure(
                    new DomainError("ACTIONS_DECODE_FAILED", "Group change actions deserialized to null."));
            }

            return DomainResult<ActionsDocument>.Success(document);
        }
        catch (Exception ex)
        {
            return DomainResult<ActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", $"Failed to decode group change actions: {ex.Message}"));
        }
    }
}
