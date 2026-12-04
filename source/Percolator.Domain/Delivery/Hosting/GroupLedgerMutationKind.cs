namespace Percolator.Domain.Delivery.Hosting;

/// <summary>
/// Classifies an opaque roster mutation committed to the relay ledger.
/// The relay cannot decrypt the roster, so the kind is declared by the presenter and
/// determines which zero-knowledge proof class the <c>IZkGroupVerifier</c> must enforce:
/// <c>Active</c> admin proofs for <see cref="AddPending"/>/<see cref="DeleteMember"/>/<see cref="ModifyTitle"/>,
/// and pending-member self-proofs for <see cref="PromotePending"/>/<see cref="DeletePending"/>.
/// </summary>
public enum GroupLedgerMutationKind
{
    AddPending = 1,
    PromotePending = 2,
    DeletePending = 3,
    DeleteMember = 4,
    ModifyTitle = 5
}

/// <summary>
/// Maps a roster mutation kind onto the zero-knowledge proof class the presenter must hold.
/// Admin mutations (invite, evict, rename) require an active-admin proof; pending-member
/// self-service mutations (accept, decline) require a pending-member self-proof.
/// Shared by client-side proving and relay-side verification so both enforce one rule.
/// </summary>
public static class GroupLedgerMutationKindExtensions
{
    public static Security.ValueObjects.ZkProofClass RequiredProofClass(this GroupLedgerMutationKind mutationKind)
    {
        return mutationKind switch
        {
            GroupLedgerMutationKind.AddPending => Security.ValueObjects.ZkProofClass.Admin,
            GroupLedgerMutationKind.DeleteMember => Security.ValueObjects.ZkProofClass.Admin,
            GroupLedgerMutationKind.ModifyTitle => Security.ValueObjects.ZkProofClass.Admin,
            GroupLedgerMutationKind.PromotePending => Security.ValueObjects.ZkProofClass.PendingMember,
            GroupLedgerMutationKind.DeletePending => Security.ValueObjects.ZkProofClass.PendingMember,
            _ => Security.ValueObjects.ZkProofClass.Admin
        };
    }
}
