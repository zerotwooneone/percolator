namespace Percolator.Domain.Delivery.Hosting;

/// <summary>
/// Classifies an opaque roster mutation committed to the relay ledger.
/// The relay cannot decrypt the roster, so the kind is declared by the presenter and
/// determines which encrypted-UUID role set the verified presenter ciphertext must appear in:
/// <c>AdminUuidCiphertexts</c> for <see cref="AddPending"/>/<see cref="DeleteMember"/>/<see cref="ModifyTitle"/>/<see cref="ModifyTimer"/>,
/// and <c>PendingUuidCiphertexts</c> for the pending-member self-service mutations
/// <see cref="PromotePending"/>/<see cref="DeletePending"/>.
/// </summary>
public enum GroupLedgerMutationKind
{
    AddPending = 1,
    PromotePending = 2,
    DeletePending = 3,
    DeleteMember = 4,
    ModifyTitle = 5,
    ModifyTimer = 6,
    ModifyRole = 7,
    ModifyMemberProfile = 8,
    ModifyAvatar = 9,
    ModifyDescription = 10
}
