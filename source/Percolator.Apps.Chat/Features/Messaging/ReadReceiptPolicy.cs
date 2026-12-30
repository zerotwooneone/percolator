namespace Percolator.Apps.Chat.Features.Messaging;

/// <summary>
/// Controls whether marking messages read also emits a wire read receipt to the peer(s).
/// Local unread clearing always runs; this models the mutually exclusive outbound variants
/// explicitly (no boolean flag arguments).
/// </summary>
public enum ReadReceiptPolicy
{
    /// <summary>Mark locally and send a <c>ReadReceiptDto</c> to the author(s).</summary>
    Send = 1,

    /// <summary>Mark locally only — zero wire receipt traffic (privacy opt-out).</summary>
    LocalOnly = 2
}
