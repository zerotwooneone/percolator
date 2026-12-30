namespace Percolator.Infrastructure.Transport.Relay;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Thread-safe singleton ephemeral store for relay anti-DoS tenancy tokens and device
/// provisioning codes. Uses opaque 32-byte CSPRNG bearer tokens with bounded dictionary
/// capacity (10,000 entries per category) and strict TTL expiration via <see cref="IDateTimeProvider"/>.
/// Dictionary keys are <c>SHA-256(token)</c> digests (<see cref="Bytes32Key"/>) — raw bearer
/// tokens never persist in managed RAM beyond the caller's frame, and lookups carry no
/// <c>StringComparer.Ordinal</c> timing variance over token bytes. Entries stay free of
/// account identifiers so anonymous upload/transfer tokens cannot be linked to an
/// <c>OwnerIdentityId</c> (IU-METADATA-MINIMIZATION).
/// </summary>
public sealed class RelayEphemeralTokenStore
{
    public const int MaxEntriesPerDictionary = 10_000;
    public const int TokenByteLength = 32;

    public static readonly TimeSpan UploadFormTokenTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan TransferCredentialTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DeviceProvisioningCodeTtl = TimeSpan.FromMinutes(10);

    private readonly record struct UploadFormEntry(long MaxBytes, DateTimeOffset ExpiresAtUtc);
    private readonly record struct ProvisioningCodeEntry(PublicIdentityId OwnerIdentityId, DateTimeOffset ExpiresAtUtc);

    private readonly IDateTimeProvider _timeProvider;
    private readonly long _maxUploadBlobBytes;
    private readonly object _sync = new();

    private readonly Dictionary<Bytes32Key, UploadFormEntry> _uploadTokens = new();
    private readonly Dictionary<Bytes32Key, DateTimeOffset> _transferCredentials = new();
    private readonly Dictionary<Bytes32Key, ProvisioningCodeEntry> _provisioningCodes = new();

    public RelayEphemeralTokenStore(
        IDateTimeProvider timeProvider,
        long maxUploadBlobBytes = RelayHostingPolicy.DefaultMaxUploadBlobBytes)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        if (maxUploadBlobBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxUploadBlobBytes));
        }

        _maxUploadBlobBytes = maxUploadBlobBytes;
    }

    public DomainResult<byte[]> IssueUploadFormToken(long maxBytes)
    {
        if (maxBytes <= 0 || maxBytes > _maxUploadBlobBytes)
        {
            return DomainResult<byte[]>.Failure(new DomainError(
                "UPLOAD_TOKEN_INVALID",
                $"Upload form maxBytes must be within 1..{_maxUploadBlobBytes}."));
        }

        lock (_sync)
        {
            var now = _timeProvider.UtcNow;
            PruneExpired(_uploadTokens, static e => e.ExpiresAtUtc, now);

            if (_uploadTokens.Count >= MaxEntriesPerDictionary)
            {
                return DomainResult<byte[]>.Failure(new DomainError(
                    "UPLOAD_TOKEN_CAPACITY_EXCEEDED",
                    "Relay upload token store has reached maximum capacity."));
            }

            var token = RandomNumberGenerator.GetBytes(TokenByteLength);
            _uploadTokens[TokenKey(token)] = new UploadFormEntry(maxBytes, now.Add(UploadFormTokenTtl));
            return DomainResult<byte[]>.Success(token);
        }
    }

    public DomainResult<long> TryConsumeUploadFormToken(ReadOnlySpan<byte> token, long requestedBytes = 0)
    {
        if (token.Length != TokenByteLength || requestedBytes < 0)
        {
            return DomainResult<long>.Failure(new DomainError(
                "UPLOAD_TOKEN_INVALID",
                "Upload token is missing, malformed, expired, replayed, or insufficient for payload size."));
        }

        var key = TokenKey(token);
        lock (_sync)
        {
            if (!_uploadTokens.Remove(key, out var entry))
            {
                return DomainResult<long>.Failure(new DomainError(
                    "UPLOAD_TOKEN_INVALID",
                    "Upload token is invalid or has already been consumed."));
            }

            if (entry.ExpiresAtUtc <= _timeProvider.UtcNow || requestedBytes > entry.MaxBytes)
            {
                return DomainResult<long>.Failure(new DomainError(
                    "UPLOAD_TOKEN_INVALID",
                    "Upload token is expired or payload exceeds authorized maxBytes."));
            }

            return DomainResult<long>.Success(entry.MaxBytes);
        }
    }

    public DomainResult<(byte[] Token, DateTimeOffset ExpiresAtUtc)> IssueTransferCredential()
    {
        lock (_sync)
        {
            var now = _timeProvider.UtcNow;
            PruneExpired(_transferCredentials, static expires => expires, now);

            if (_transferCredentials.Count >= MaxEntriesPerDictionary)
            {
                return DomainResult<(byte[] Token, DateTimeOffset ExpiresAtUtc)>.Failure(new DomainError(
                    "TRANSFER_CREDENTIAL_CAPACITY_EXCEEDED",
                    "Relay transfer credential store has reached maximum capacity."));
            }

            var token = RandomNumberGenerator.GetBytes(TokenByteLength);
            var expiresAtUtc = now.Add(TransferCredentialTtl);
            _transferCredentials[TokenKey(token)] = expiresAtUtc;
            return DomainResult<(byte[] Token, DateTimeOffset ExpiresAtUtc)>.Success((token, expiresAtUtc));
        }
    }

    public DomainResult ValidateTransferCredential(ReadOnlySpan<byte> token)
    {
        if (token.Length != TokenByteLength)
        {
            return DomainResult.Failure(new DomainError(
                "TRANSFER_CREDENTIAL_INVALID",
                "Transfer credential is missing, malformed, or expired."));
        }

        var key = TokenKey(token);
        lock (_sync)
        {
            if (!_transferCredentials.TryGetValue(key, out var expiresAtUtc))
            {
                return DomainResult.Failure(new DomainError(
                    "TRANSFER_CREDENTIAL_INVALID",
                    "Transfer credential is invalid."));
            }

            if (expiresAtUtc <= _timeProvider.UtcNow)
            {
                _transferCredentials.Remove(key);
                return DomainResult.Failure(new DomainError(
                    "TRANSFER_CREDENTIAL_INVALID",
                    "Transfer credential has expired."));
            }

            return DomainResult.Success();
        }
    }

    public DomainResult<string> IssueDeviceProvisioningCode(PublicIdentityId ownerIdentityId)
    {
        if (!ownerIdentityId.IsValid)
        {
            return DomainResult<string>.Failure(new DomainError(
                "PROVISIONING_CODE_INVALID",
                "Owner identity id must be valid."));
        }

        lock (_sync)
        {
            var now = _timeProvider.UtcNow;
            PruneExpired(_provisioningCodes, static e => e.ExpiresAtUtc, now);

            if (_provisioningCodes.Count >= MaxEntriesPerDictionary)
            {
                return DomainResult<string>.Failure(new DomainError(
                    "PROVISIONING_CODE_CAPACITY_EXCEEDED",
                    "Relay device provisioning code store has reached maximum capacity."));
            }

            var codeBytes = RandomNumberGenerator.GetBytes(TokenByteLength);
            var code = Convert.ToHexString(codeBytes);
            _provisioningCodes[TokenKey(codeBytes)] = new ProvisioningCodeEntry(ownerIdentityId, now.Add(DeviceProvisioningCodeTtl));
            return DomainResult<string>.Success(code);
        }
    }

    public DomainResult<PublicIdentityId> TryConsumeDeviceProvisioningCode(string code, PublicIdentityId expectedOwnerId)
    {
        if (string.IsNullOrWhiteSpace(code) || !expectedOwnerId.IsValid)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                "PROVISIONING_CODE_INVALID",
                "Device provisioning code is missing or invalid."));
        }

        byte[] codeBytes;
        try
        {
            codeBytes = Convert.FromHexString(code);
        }
        catch (FormatException)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                "PROVISIONING_CODE_INVALID",
                "Device provisioning code is missing or invalid."));
        }

        lock (_sync)
        {
            if (!_provisioningCodes.Remove(TokenKey(codeBytes), out var entry))
            {
                return DomainResult<PublicIdentityId>.Failure(new DomainError(
                    "PROVISIONING_CODE_INVALID",
                    "Device provisioning code is invalid or has already been consumed."));
            }

            if (entry.ExpiresAtUtc <= _timeProvider.UtcNow || entry.OwnerIdentityId != expectedOwnerId)
            {
                return DomainResult<PublicIdentityId>.Failure(new DomainError(
                    "PROVISIONING_CODE_INVALID",
                    "Device provisioning code is expired or does not match the target account."));
            }

            return DomainResult<PublicIdentityId>.Success(entry.OwnerIdentityId);
        }
    }

    private static Bytes32Key TokenKey(ReadOnlySpan<byte> token) =>
        new(SHA256.HashData(token));

    private static void PruneExpired<TValue>(
        Dictionary<Bytes32Key, TValue> map,
        Func<TValue, DateTimeOffset> getExpiresAt,
        DateTimeOffset now)
    {
        List<Bytes32Key>? expired = null;
        foreach (var kv in map)
        {
            if (getExpiresAt(kv.Value) <= now)
            {
                expired ??= [];
                expired.Add(kv.Key);
            }
        }

        if (expired != null)
        {
            foreach (var key in expired)
            {
                map.Remove(key);
            }
        }
    }
}
