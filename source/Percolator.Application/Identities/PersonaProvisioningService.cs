namespace Percolator.Application.Identities;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

public sealed class PersonaProvisioningService : IPersonaProvisioningService
{
    private readonly IIdentityProfileRepository _profileRepo;
    private readonly ILocalIdentityKeyStore _keyStore;
    private readonly IPrivatePreKeyStore _preKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;

    public PersonaProvisioningService(
        IIdentityProfileRepository profileRepo,
        ILocalIdentityKeyStore keyStore,
        IPrivatePreKeyStore preKeyStore,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider)
    {
        _profileRepo = profileRepo ?? throw new ArgumentNullException(nameof(profileRepo));
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _preKeyStore = preKeyStore ?? throw new ArgumentNullException(nameof(preKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<DomainResult<ProvisionedPersonaIdentity>> ProvisionUserPersonaAsync(
        PublicIdentityId identityId,
        string displayName,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        if (!identityId.IsValid)
        {
            return DomainResult<ProvisionedPersonaIdentity>.Failure(
                new DomainError("INVALID_IDENTITY_ID", "Identity ID must be valid."));
        }
        if (!deviceId.IsValid)
        {
            return DomainResult<ProvisionedPersonaIdentity>.Failure(
                new DomainError("INVALID_DEVICE_ID", "Device ID must be valid."));
        }

        var profileResult = IdentityProfile.Create(
            identityId, (displayName ?? string.Empty).Trim(), IdentityRole.UserPersona, _timeProvider);
        if (profileResult.IsFailure)
        {
            return DomainResult<ProvisionedPersonaIdentity>.Failure(profileResult.Error!);
        }

        var (ikPriv, ikPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var (spkPriv, spkPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var (pqPriv, pqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        using var profileKey = ProfileKey.Generate();
        try
        {
            var identityKey = IdentityKey.FromSpan(ikPub.Span);
            await _keyStore.SaveIdentityKeysAsync(identityId, ikPriv, identityKey, profileKey, ct).ConfigureAwait(false);

            var spkSig = DeviceLinkProof.FromSpan(_cryptoEngine.SignEd25519(ikPriv.Span, spkPub.Span));
            var spkId = await _preKeyStore.StoreSignedPreKeyAsync(identityId, deviceId, spkPriv, spkPub, spkSig, ct).ConfigureAwait(false);

            var pqSig = DeviceLinkProof.FromSpan(_cryptoEngine.SignEd25519(ikPriv.Span, pqPub.Span));
            var pqSpkId = await _preKeyStore.StorePqSignedPreKeyAsync(identityId, deviceId, pqPriv, pqPub, pqSig, ct).ConfigureAwait(false);

            await _profileRepo.SaveAsync(profileResult.Value!, ct).ConfigureAwait(false);

            return DomainResult<ProvisionedPersonaIdentity>.Success(
                new ProvisionedPersonaIdentity(identityId, profileResult.Value!.DisplayName, identityKey, spkId, pqSpkId));
        }
        finally
        {
            ikPriv.Dispose();
            spkPriv.Dispose();
            pqPriv.Dispose();
        }
    }
}
