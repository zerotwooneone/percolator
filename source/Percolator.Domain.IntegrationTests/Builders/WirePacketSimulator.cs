using System.Text;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.IntegrationTests.TestDoubles;

namespace Percolator.Domain.IntegrationTests.Builders;

public sealed record WirePacket(
    uint Counter,
    byte[] Ciphertext,
    byte[] Nonce,
    DhPublicKey? EphemeralPublicKey,
    byte[]? Signature = null,
    byte[]? AssociatedData = null,
    string? Plaintext = null,
    uint PreviousChainLength = 0)
{
    public byte[] Ciphertext { get; set; } = Ciphertext;
    public byte[] Nonce { get; set; } = Nonce;
    public byte[]? Signature { get; set; } = Signature;

    public void CorruptCiphertext()
    {
        if (Ciphertext.Length > 0)
        {
            Ciphertext[0] ^= 0xFF;
        }
    }

    public void CorruptSignature()
    {
        if (Signature != null && Signature.Length > 0)
        {
            Signature[0] ^= 0xFF;
        }
    }

    public void CorruptNonce()
    {
        if (Nonce.Length > 0)
        {
            Nonce[0] ^= 0xFF;
        }
    }
}

/// <summary>
/// Direct-session wire simulation only. Group Sender Key cryptography is no longer modeled
/// in domain scenario tests — the native ratchet is an Infrastructure concern (CRYPTO-003)
/// covered by native round-trip tests against Signal.Interop.
/// </summary>
public static class WirePacketSimulator
{
    public static WirePacket PackDirect(
        DirectRatchetSession senderSession,
        string plaintext,
        ScenarioCryptoEngine engine,
        byte[]? associatedData = null)
    {
        var step = senderSession.StepSendingChain(engine);
        if (step.IsFailure)
        {
            throw new InvalidOperationException($"Cannot step sending chain: {step.Error.Description}");
        }

        var (counter, messageKey, ephemKey) = step.Value;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            var nonce = expanded.Nonce.ToArray();

            var aad = associatedData ?? Encoding.UTF8.GetBytes($"aad-{counter}");
            var ciphertext = engine.EncryptAesGcm(
                expanded.CipherKey,
                nonce,
                Encoding.UTF8.GetBytes(plaintext),
                aad);

            return new WirePacket(
                counter,
                ciphertext,
                nonce,
                ephemKey,
                AssociatedData: aad,
                Plaintext: plaintext,
                PreviousChainLength: senderSession.PreviousSendingChainLength);
        }
    }

    public static string UnpackDirect(
        DirectRatchetSession receiverSession,
        WirePacket packet,
        ScenarioCryptoEngine engine)
    {
        // Consume the message key from the matching receiver chain; when the sender's
        // ratchet key is unknown (new DH turn) step the ratchet first, which keeps every
        // prior receiver chain live for delayed out-of-order packets.
        var keyResult = receiverSession.ConsumeReceivingKey(packet.EphemeralPublicKey, packet.Counter, engine);
        if (keyResult.IsFailure && keyResult.Error.Code == "RECEIVER_CHAIN_NOT_FOUND" && packet.EphemeralPublicKey != null)
        {
            var ratchetResult = receiverSession.StepDhRatchet(packet.EphemeralPublicKey, engine);
            if (ratchetResult.IsFailure)
            {
                throw new InvalidOperationException($"DH ratchet failed: {ratchetResult.Error.Description}");
            }

            keyResult = receiverSession.ConsumeReceivingKey(packet.EphemeralPublicKey, packet.Counter, engine);
        }

        if (keyResult.IsFailure)
        {
            throw new InvalidOperationException($"Consume receiving key failed: {keyResult.Error.Description}");
        }

        using (keyResult.Value)
        using (var expanded = keyResult.Value.Expand(packet.Counter))
        {
            var decryptedBytes = engine.DecryptAesGcm(
                expanded.CipherKey,
                expanded.Nonce,
                packet.Ciphertext,
                packet.AssociatedData ?? Encoding.UTF8.GetBytes($"aad-{packet.Counter}"));

            return Encoding.UTF8.GetString(decryptedBytes);
        }
    }
}
