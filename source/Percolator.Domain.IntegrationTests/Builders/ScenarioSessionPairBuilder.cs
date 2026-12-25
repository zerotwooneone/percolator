using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Security;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.IntegrationTests.TestDoubles;

namespace Percolator.Domain.IntegrationTests.Builders;

public sealed class ScenarioSessionPairBuilder
{
    private readonly ScenarioParticipant _initiator;
    private readonly ScenarioParticipant _responder;
    private readonly ScenarioCryptoEngine _engine;

    private ScenarioSessionPairBuilder(ScenarioParticipant initiator, ScenarioParticipant responder, ScenarioCryptoEngine engine)
    {
        _initiator = initiator;
        _responder = responder;
        _engine = engine;
    }

    public static ScenarioSessionPairBuilder Between(ScenarioParticipant initiator, ScenarioParticipant responder, ScenarioCryptoEngine engine)
        => new(initiator, responder, engine);

    public (DirectRatchetSession InitiatorSession, DirectRatchetSession ResponderSession) ViaDirectX3dh()
    {
        var responderBundle = _responder.CreatePreKeyBundle();
        var x3dhInit = X3dhAgreement.Initiate(
            _initiator.IdentityPrivateKey.Span,
            _initiator.IdentityPublicKey,
            responderBundle,
            _engine).Value!;

        var initSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _initiator.IdentityId,
            _initiator.DeviceId,
            _responder.IdentityId,
            _responder.DeviceId,
            x3dhInit,
            _responder.SignedPreKeyPublic,
            _responder.IdentityPublicKey,
            _engine).Value!;

        var storedPqKey = _responder.PreKeyStore.GetPqSignedPreKeyAsync(
            _responder.IdentityId, _responder.DeviceId, responderBundle.PqPreKeyId).GetAwaiter().GetResult()!;
        SharedSecret responderMasterSecret;
        using (storedPqKey.PrivateKey)
        {
            responderMasterSecret = X3dhAgreement.Receive(
                _responder.IdentityPrivateKey.Span,
                _responder.SignedPreKeyPrivate.Span,
                receiverOneTimePreKeyPrivateKeyOrEmpty: default,
                storedPqKey.PrivateKey,
                _initiator.IdentityPublicKey,
                x3dhInit.EphemeralPublicKey,
                x3dhInit.PqKemCiphertext,
                _engine).Value!;
        }

        var respSession = DirectRatchetSession.CreateFromX3dhResponder(
            _responder.IdentityId,
            _responder.DeviceId,
            _initiator.IdentityId,
            _initiator.DeviceId,
            _responder.IdentityPublicKey,

            _initiator.IdentityPublicKey,

            responderMasterSecret,
            x3dhInit.EphemeralPublicKey,
            _engine).Value!;

        return (initSession, respSession);
    }

    public async Task<(DirectRatchetSession InitiatorSession, DirectRatchetSession ResponderSession)> ViaRelayedOpkAsync(
        RelayHostedPreKeyBundle hostedBundle)
    {
        var consumedBundle = hostedBundle.ConsumeBundle().Value!;
        uint opkId = consumedBundle.OneTimePreKeyId;

        var x3dhInit = X3dhAgreement.Initiate(
            _initiator.IdentityPrivateKey.Span,
            _initiator.IdentityPublicKey,
            consumedBundle,
            _engine).Value!;

        var initSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _initiator.IdentityId,
            _initiator.DeviceId,
            _responder.IdentityId,
            _responder.DeviceId,
            x3dhInit,
            _responder.SignedPreKeyPublic,
            _responder.IdentityPublicKey,
            _engine).Value!;

        var consumedOpkPriv = await _responder.PreKeyStore.TryConsumeOneTimePreKeyPrivateAsync(
            _responder.IdentityId, _responder.DeviceId, opkId);

        var storedPqKey = await _responder.PreKeyStore.GetPqSignedPreKeyAsync(
            _responder.IdentityId, _responder.DeviceId, consumedBundle.PqPreKeyId);
        SharedSecret responderMasterSecret;
        using (storedPqKey!.PrivateKey)
        {
            responderMasterSecret = X3dhAgreement.Receive(
                _responder.IdentityPrivateKey.Span,
                _responder.SignedPreKeyPrivate.Span,
                consumedOpkPriv!.Span,
                storedPqKey.PrivateKey,
                _initiator.IdentityPublicKey,
                x3dhInit.EphemeralPublicKey,
                x3dhInit.PqKemCiphertext,
                _engine).Value!;
        }

        var respSession = DirectRatchetSession.CreateFromX3dhResponder(
            _responder.IdentityId,
            _responder.DeviceId,
            _initiator.IdentityId,
            _initiator.DeviceId,
            _responder.IdentityPublicKey,

            _initiator.IdentityPublicKey,

            responderMasterSecret,
            x3dhInit.EphemeralPublicKey,
            _engine).Value!;

        return (initSession, respSession);
    }

    public async Task<(DirectRatchetSession InitiatorSession, DirectRatchetSession ResponderSession)> ViaPinnedPeerInvitationAsync(
        Percolator.Domain.Identities.ValueObjects.PeerInvitation invitation,
        RelayHostedPreKeyBundle hostedBundle)
    {
        var consumedBundle = hostedBundle.ConsumeBundle().Value!;
        var verifyResult = invitation.VerifyFetchedBundle(consumedBundle, _engine);
        if (verifyResult.IsFailure)
        {
            throw new InvalidOperationException($"Bundle verification failed: {verifyResult.Error.Code} - {verifyResult.Error.Description}");
        }

        uint opkId = consumedBundle.OneTimePreKeyId;

        var x3dhInit = X3dhAgreement.Initiate(
            _initiator.IdentityPrivateKey.Span,
            _initiator.IdentityPublicKey,
            consumedBundle,
            _engine).Value!;

        var initSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _initiator.IdentityId,
            _initiator.DeviceId,
            _responder.IdentityId,
            _responder.DeviceId,
            x3dhInit,
            consumedBundle.SignedPreKey,
            _responder.IdentityPublicKey,
            _engine).Value!;

        var consumedOpkPriv = await _responder.PreKeyStore.TryConsumeOneTimePreKeyPrivateAsync(
            _responder.IdentityId, _responder.DeviceId, opkId);

        var storedSpkPriv = await _responder.PreKeyStore.GetSignedPreKeyPrivateAsync(
            _responder.IdentityId, _responder.DeviceId, consumedBundle.SignedPreKeyId);
        var storedPqKey = await _responder.PreKeyStore.GetPqSignedPreKeyAsync(
            _responder.IdentityId, _responder.DeviceId, consumedBundle.PqPreKeyId);

        var spkPrivSpan = storedSpkPriv != null ? storedSpkPriv.Span : _responder.SignedPreKeyPrivate.Span;
        SharedSecret responderMasterSecret;
        using (storedPqKey!.PrivateKey)
        {
            responderMasterSecret = X3dhAgreement.Receive(
                _responder.IdentityPrivateKey.Span,
                spkPrivSpan,
                consumedOpkPriv != null ? consumedOpkPriv.Span : default,
                storedPqKey.PrivateKey,
                _initiator.IdentityPublicKey,
                x3dhInit.EphemeralPublicKey,
                x3dhInit.PqKemCiphertext,
                _engine).Value!;
        }

        var respSession = DirectRatchetSession.CreateFromX3dhResponder(
            _responder.IdentityId,
            _responder.DeviceId,
            _initiator.IdentityId,
            _initiator.DeviceId,
            _responder.IdentityPublicKey,

            _initiator.IdentityPublicKey,

            responderMasterSecret,
            x3dhInit.EphemeralPublicKey,
            _engine).Value!;

        return (initSession, respSession);
    }
}

