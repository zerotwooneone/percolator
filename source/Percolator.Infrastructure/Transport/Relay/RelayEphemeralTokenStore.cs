namespace Percolator.Infrastructure.Transport.Relay;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Thread-safe singleton ephemeral store for relay anti-DoS tenancy tokens and device
/// provisioning codes. Uses opaque 32-byte CSPRNG bearer tokens with bounded dictionary
/// capacity (10,000 entries per category) and strict TTL expiration via <see cref="IDateTimeProvider"/>.
/// Zero bespoke cryptography, zero signing-key reuse, and zero SQLite persistence.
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
    private readonly object _sync = new();

    private readonly Dictionary<string, UploadFormEntry> _uploadTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _transferCredentials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProvisioningCodeEntry> _provisioningCodes = new(StringComparer.Ordinal);

    public RelayEphemeralTokenStore(IDateTimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public DomainResult<byte[]> IssueUploadFormToken(long maxBytes)
    {
        if (maxBytes <= 0)
        {
            return DomainResult<byte[]>.Failure(new DomainError(
                "UPLOAD_TOKEN_INVALID",
                "Upload form maxBytes must be greater than zero."));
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
            var key = Convert.ToHexString(token);
            _uploadTokens[key] = new UploadFormEntry(maxBytes, now.Add(UploadFormTokenTtl));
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

        var key = Convert.ToHexString(token);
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
            _transferCredentials[Convert.ToHexString(token)] = expiresAtUtc;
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

        var key = Convert.ToHexString(token);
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
            _provisioningCodes[code] = new ProvisioningCodeEntry(ownerIdentityId, now.Add(DeviceProvisioningCodeTtl));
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

        lock (_sync)
        {
            if (!_provisioningCodes.Remove(code, out var entry))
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

    private static void PruneExpired<TValue>(
        Dictionary<string, TValue> map,
        Func<TValue, DateTimeOffset> getExpiresAt,
        DateTimeOffset now)
    {
        List<string>? expired = null;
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
