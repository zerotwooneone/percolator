using System.ComponentModel;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.Events;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Domain.Identities.Model;

public sealed class IdentityProfile : AggregateRoot<PublicIdentityId>
{
    public const int MaxStatusBioLength = 512;
    public const int MaxAvatarPngBytes = 512 * 1024;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public override PublicIdentityId Id { get; }
    public string DisplayName { get; private set; }
    public string? StatusBio { get; private set; }
    public byte[]? AvatarPng { get; private set; }
    public IdentityRole Role { get; private set; }
    public IdentityState State { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? DisabledAtUtc { get; private set; }
    public uint ProfileRevision { get; private set; } = 1;

    private IdentityProfile(
        PublicIdentityId id,
        string displayName,
        IdentityRole role,
        IdentityState state,
        DateTimeOffset createdAtUtc)
    {
        Id = id;
        DisplayName = displayName;
        Role = role;
        State = state;
        CreatedAtUtc = createdAtUtc;
        DisabledAtUtc = null;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IdentityProfile Rehydrate(
        PublicIdentityId id,
        string displayName,
        IdentityRole role,
        IdentityState state,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? disabledAtUtc,
        uint profileRevision,
        string? statusBio = null,
        byte[]? avatarPng = null)
    {
        if (!id.IsValid) throw new ArgumentException("PublicIdentityId cannot be empty.", nameof(id));
        if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("DisplayName cannot be null or whitespace.", nameof(displayName));
        if (state == IdentityState.Disabled && !disabledAtUtc.HasValue) throw new ArgumentException("Disabled identity must have a DisabledAtUtc timestamp.", nameof(disabledAtUtc));
        if (state != IdentityState.Disabled && disabledAtUtc.HasValue) throw new ArgumentException("Non-disabled identity cannot have a DisabledAtUtc timestamp.", nameof(disabledAtUtc));
        if (profileRevision < 1) throw new ArgumentOutOfRangeException(nameof(profileRevision));

        var profile = new IdentityProfile(id, displayName, role, state, createdAtUtc)
        {
            DisabledAtUtc = disabledAtUtc,
            ProfileRevision = profileRevision,
            StatusBio = statusBio,
            AvatarPng = avatarPng
        };
        return profile;
    }

    public static DomainResult<IdentityProfile> Create(
        PublicIdentityId id,
        string displayName,
        IdentityRole role,
        IDateTimeProvider timeProvider)
    {
        if (!id.IsValid)
        {
            return DomainResult<IdentityProfile>.Failure(new DomainError("INVALID_IDENTITY_ID", "PublicIdentityId cannot be empty."));
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            return DomainResult<IdentityProfile>.Failure(new DomainError("INVALID_DISPLAY_NAME", "DisplayName cannot be null or whitespace."));
        }

        var profile = new IdentityProfile(id, displayName.Trim(), role, IdentityState.Active, timeProvider.UtcNow);
        return DomainResult<IdentityProfile>.Success(profile);
    }

    public DomainResult Disable(IDateTimeProvider timeProvider)
    {
        if (State == IdentityState.Suspended)
        {
            return DomainResult.Failure(new DomainError("SUSPENDED_IDENTITY", "Cannot disable a suspended identity."));
        }

        if (State == IdentityState.Disabled)
        {
            return DomainResult.Success();
        }

        State = IdentityState.Disabled;
        DisabledAtUtc = timeProvider.UtcNow;

        AddDomainEvent(new IdentityDisabledEvent(Id, DisabledAtUtc.Value));

        return DomainResult.Success();
    }

    public DomainResult Enable(IDateTimeProvider timeProvider)
    {
        if (State == IdentityState.Suspended)
        {
            return DomainResult.Failure(new DomainError("SUSPENDED_IDENTITY", "Cannot enable a suspended identity."));
        }

        if (State == IdentityState.Active)
        {
            return DomainResult.Success();
        }

        State = IdentityState.Active;
        DisabledAtUtc = null;

        return DomainResult.Success();
    }

    public DomainResult Rename(string newDisplayName)
    {
        if (string.IsNullOrWhiteSpace(newDisplayName))
        {
            return DomainResult.Failure(new DomainError("INVALID_DISPLAY_NAME", "DisplayName cannot be empty."));
        }

        DisplayName = newDisplayName.Trim();
        return DomainResult.Success();
    }

    public DomainResult UpdateProfileDetails(string displayName, string? statusBio, byte[]? avatarPng)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 64)
        {
            return DomainResult.Failure(new DomainError("INVALID_DISPLAY_NAME", "DisplayName cannot be empty and must be 64 characters or fewer."));
        }

        if (statusBio?.Length > MaxStatusBioLength)
        {
            return DomainResult.Failure(new DomainError("INVALID_STATUS_BIO", $"StatusBio must be {MaxStatusBioLength} characters or fewer."));
        }

        if (avatarPng is not null)
        {
            if (avatarPng.Length is <= 8 or > MaxAvatarPngBytes)
            {
                return DomainResult.Failure(new DomainError("INVALID_AVATAR", $"Avatar PNG must be larger than 8 bytes and at most {MaxAvatarPngBytes} bytes."));
            }

            if (!avatarPng.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
            {
                return DomainResult.Failure(new DomainError("INVALID_AVATAR", "Avatar must be a PNG image."));
            }
        }

        DisplayName = displayName.Trim();
        StatusBio = statusBio;
        AvatarPng = avatarPng is null ? null : (byte[])avatarPng.Clone();
        return DomainResult.Success();
    }

    public uint AdvanceProfileRevision() => ++ProfileRevision;
}
