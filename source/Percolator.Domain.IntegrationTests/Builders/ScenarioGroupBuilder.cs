using System.Security.Cryptography;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.IntegrationTests.TestDoubles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.IntegrationTests.Builders;

/// <summary>
/// Scenario group context. Group Sender Key cryptography is no longer modeled in domain
/// scenario tests — the native ratchet is an Infrastructure concern (CRYPTO-003); this
/// context models only the channel aggregate and the relay-side ledger.
/// </summary>
public sealed class ScenarioGroupContext : IDisposable
{
    public GroupChannel Channel { get; }
    public RelayGroupLedger Ledger { get; }
    public GroupCredentials Credentials { get; }
    public ScenarioParticipant Admin { get; }
    public IReadOnlyList<ScenarioParticipant> Members { get; }

    public ScenarioGroupContext(
        GroupChannel channel,
        RelayGroupLedger ledger,
        GroupCredentials credentials,
        ScenarioParticipant admin,
        IReadOnlyList<ScenarioParticipant> members)
    {
        Channel = channel;
        Ledger = ledger;
        Credentials = credentials;
        Admin = admin;
        Members = members;
    }

    public void Dispose()
    {
        Credentials.Dispose();
    }
}

public sealed class ScenarioGroupBuilder
{
    private readonly string _name;
    private readonly ScenarioParticipant _admin;
    private readonly List<ScenarioParticipant> _members = new();
    private readonly ScenarioCryptoEngine _cryptoEngine;
    private readonly ScenarioZkProofEngine _zkEngine;
    private readonly IDateTimeProvider _timeProvider;

    /// <summary>
    /// Canned scenario server secret params. Verification in scenario tests is performed by
    /// <see cref="ScenarioZkProofEngine"/>, which ignores them — they exist only to satisfy
    /// the ledger's real signature.
    /// </summary>
    public static readonly ServerSecretParamsBytes ScenarioServerSecretParams =
        ServerSecretParamsBytes.FromSpan(new byte[64]);

    public ScenarioGroupBuilder(
        string name,
        ScenarioParticipant admin,
        ScenarioCryptoEngine cryptoEngine,
        ScenarioZkProofEngine zkEngine,
        IDateTimeProvider timeProvider)
    {
        _name = name;
        _admin = admin;
        _cryptoEngine = cryptoEngine;
        _zkEngine = zkEngine;
        _timeProvider = timeProvider;
        _members.Add(admin);
    }

    public static ScenarioGroupBuilder Create(
        string name,
        ScenarioParticipant admin,
        ScenarioCryptoEngine cryptoEngine,
        ScenarioZkProofEngine zkEngine,
        IDateTimeProvider timeProvider)
        => new(name, admin, cryptoEngine, zkEngine, timeProvider);

    public ScenarioGroupBuilder WithMember(ScenarioParticipant member)
    {
        if (!_members.Contains(member))
        {
            _members.Add(member);
        }
        return this;
    }

    public async Task<ScenarioGroupContext> BuildAsync(
        IGroupCredentialsRepository repo,
        PublicIdentityId? relayId = null)
    {
        var channelId = ChannelId.New();
        var relay = relayId ?? PublicIdentityId.New();

        // 1. GroupChannel
        var channelResult = GroupChannel.CreateGenesis(channelId, _admin.IdentityId, _name, _timeProvider);
        var channel = channelResult.Value!;

        foreach (var member in _members.Where(m => m != _admin))
        {
            channel.InviteMember(_admin.IdentityId, member.IdentityId, ChannelRole.Member, _timeProvider);
            channel.PromotePendingMember(member.IdentityId, _timeProvider);
        }

        // 2. GroupCredentials — no AuthCredentialMac: relay-issued credentials replaced the
        // shared MAC secret entirely (CRYPTO-003).
        var masterBytes = new byte[32];
        RandomNumberGenerator.Fill(masterBytes);
        var masterKey = GroupMasterKey.FromSpan(masterBytes);

        var publicParams = ZkGroupPublicParams.FromBytesOwned(new byte[64]);
        var credentials = GroupCredentials.CreateGenesis(channelId, masterKey, publicParams).Value!;
        await repo.SaveAsync(credentials);

        // 3. RelayGroupLedger — genesis role sets derived from the scenario participants
        // through the deterministic scenario ciphertext mapping. The admin is in both the
        // admin and active sets; regular members start active (the builder promotes them
        // immediately above, mirroring the channel-side flow).
        var genesisBlob = EncryptedEntriesBlob.FromSpan(new byte[128]);

        var adminSet = new HashSet<UuidCiphertextBytes> { ScenarioZkProofEngine.CiphertextFor(_admin.IdentityId) };
        var activeSet = new HashSet<UuidCiphertextBytes>(_members.Select(m => ScenarioZkProofEngine.CiphertextFor(m.IdentityId)));
        var pendingSet = new HashSet<UuidCiphertextBytes>();

        var ledger = RelayGroupLedger.CreateGenesis(
            channelId,
            relay,
            genesisBlob,
            publicParams,
            adminSet,
            activeSet,
            pendingSet,
            _zkEngine.CreateScenarioPresentation(_admin.IdentityId),
            ScenarioServerSecretParams,
            _zkEngine,
            _timeProvider).Value!;

        return new ScenarioGroupContext(channel, ledger, credentials, _admin, _members);
    }
}
