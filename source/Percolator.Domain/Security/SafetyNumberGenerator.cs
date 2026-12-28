namespace Percolator.Domain.Security;

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Signal's deterministic 60-digit Safety Number (Version 2 / UUID-ACI iterated
/// SHA-512 algorithm, 5,200 iterations per party). Two parties comparing the same
/// fingerprint out-of-band gain assurance that no relay is holding a substituted
/// identity key.
/// </summary>
public static class SafetyNumberGenerator
{
    private const int Iterations = 5200;
    private const int ChunkCount = 6;
    private const int ChunkStride = 5;

    /// <summary>
    /// Computes the 60-digit fingerprint for the (local, remote) identity pair.
    /// The result is party-order independent: each side's 30-digit half is
    /// concatenated in ordinal order of the digit strings.
    /// </summary>
    public static SafetyNumber Compute60DigitFingerprint(
        PublicIdentityId localId, IdentityKey localKey,
        PublicIdentityId remoteId, IdentityKey remoteKey)
    {
        ArgumentNullException.ThrowIfNull(localKey);
        ArgumentNullException.ThrowIfNull(remoteKey);

        var local30 = ComputePartyDigits(localId, localKey);
        var remote30 = ComputePartyDigits(remoteId, remoteKey);

        var raw60 = string.CompareOrdinal(local30, remote30) <= 0
            ? local30 + remote30
            : remote30 + local30;
        return SafetyNumber.FromDigits(raw60);
    }

    /// <summary>
    /// Formats a <see cref="SafetyNumber"/> as 3 lines of 4 space-separated 5-digit
    /// groups ("XXXXX XXXXX XXXXX XXXXX\nXXXXX ..."). Presentation-only — callers in
    /// view models or converters, never persistence.
    /// </summary>
    public static string FormatSafetyNumberBlocks(SafetyNumber safetyNumber)
    {
        ArgumentNullException.ThrowIfNull(safetyNumber);

        var raw60 = safetyNumber.Value;
        var sb = new StringBuilder(60 + 11 + 2);
        for (var i = 0; i < 60; i += 5)
        {
            if (i > 0 && i % 20 == 0)
            {
                sb.Append('\n');
            }
            else if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(raw60, i, 5);
        }

        return sb.ToString();
    }

    private static string ComputePartyDigits(PublicIdentityId id, IdentityKey key)
    {
        // Round 0: [0x00, 0x02] (2-byte big-endian version) || key(32) || id(16) = 50 bytes
        var round0 = new byte[2 + 32 + 16];
        round0[0] = 0x00;
        round0[1] = 0x02;
        key.Span.CopyTo(round0.AsSpan(2, 32));
        id.ToByteArray().CopyTo(round0, 2 + 32);

        var digest = SHA512.HashData(round0);

        // Rounds 1..5199: digest(64) || key(32) = 96 bytes
        var roundN = new byte[64 + 32];
        key.Span.CopyTo(roundN.AsSpan(64, 32));
        for (var i = 1; i < Iterations; i++)
        {
            digest.CopyTo(roundN, 0);
            digest = SHA512.HashData(roundN);
        }

        // 6 chunks of 5 bytes at offsets 0,5,10,15,20,25 -> 6 x 5-digit groups
        var chars = new char[30];
        var pos = 0;
        for (var c = 0; c < ChunkCount; c++)
        {
            var o = c * ChunkStride;
            var val = ((ulong)digest[o] << 32)
                | ((ulong)digest[o + 1] << 24)
                | ((ulong)digest[o + 2] << 16)
                | ((ulong)digest[o + 3] << 8)
                | digest[o + 4];
            var group = (val % 100_000UL).ToString("D5", CultureInfo.InvariantCulture);
            group.CopyTo(0, chars, pos, 5);
            pos += 5;
        }

        return new string(chars);
    }
}
