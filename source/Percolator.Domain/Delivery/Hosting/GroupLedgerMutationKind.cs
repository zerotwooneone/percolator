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
