namespace Percolator.ApplicationIntegrationTests.Harness;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Percolator.ApplicationIntegrationTests.Harness.Builders;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Transport;

public sealed class TestNetworkTopology : IAsyncDisposable
{
    private readonly List<TestRelayServer> _relays = new();
    private readonly List<TestPersonaNode> _personas = new();

    public IReadOnlyList<TestRelayServer> Relays => _relays;
    public IReadOnlyList<TestPersonaNode> Personas => _personas;

    public PersonaSetupBuilder Persona(string displayName) => new(this, displayName);

    public Task<DirectChatScenarioDriver> ConnectViaInviteUrlAsync(
        TestPersonaNode inviter,
        TestPersonaNode invitee,
        TestRelayServer relay,
        bool syncProfiles = true) =>
        DirectChatScenarioDriver.ConnectViaInviteUrlAsync(inviter, invitee, relay, syncProfiles);

    /// <summary>Endpoint-form overload — pairs personas against any reachable relay.</summary>
    public Task<DirectChatScenarioDriver> ConnectViaInviteUrlAsync(
        TestPersonaNode inviter,
        TestPersonaNode invitee,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        bool syncProfiles = true) =>
        DirectChatScenarioDriver.ConnectViaInviteUrlAsync(inviter, invitee, relayEndpoint, relayIdentityId, syncProfiles);

    public Task<GroupScenarioDriver> CreateGroupScenarioAsync(
        TestPersonaNode creator,
        TestRelayServer relay,
        string groupName,
        IReadOnlyList<TestPersonaNode> initialInvitees,
        bool autoAcceptInitialInvitees = true) =>
        GroupScenarioDriver.CreateAsync(creator, relay, groupName, initialInvitees, autoAcceptInitialInvitees);

    public FileTransferBundleBuilder FileTransfer(
        TestPersonaNode sender,
        ChannelId channelId,
        IReadOnlyList<TestPersonaNode> recipients,
        string tempRoot,
        string bundleName = "TestBundle") =>
        new(sender, channelId, recipients, tempRoot, bundleName);

    public async Task<TestRelayServer> CreateRelayAsync(
        RelayHostingPolicy? initialPolicy = null,
        AuthenticatedMemberRateLimiterOptions? rateLimiterOptions = null,
        PostgresRelayStorageOptions? postgresOptions = null)
    {
        var relay = await TestRelayServer.StartAsync(
                initialPolicy, rateLimiterOptions, postgresOptions)
            .ConfigureAwait(false);
        _relays.Add(relay);
        return relay;
    }

    public async Task<TestPersonaNode> CreatePersonaAsync(
        string displayName = "Persona",
        string? sqliteFilePath = null,
        bool blockDirectIce = false)
    {
        var persona = await TestPersonaNode.CreateAsync(displayName, sqliteFilePath, blockDirectIce).ConfigureAwait(false);
        _personas.Add(persona);
        return persona;
    }

    public void TrackPersona(TestPersonaNode persona) => _personas.Add(persona);

    /// <summary>Thin <see cref="TestRelayServer"/> overload — forwards its endpoint + identity.</summary>
    public Task PairPersonasAsync(TestPersonaNode inviter, TestPersonaNode invitee, TestRelayServer sharedRelay) =>
        PairPersonasAsync(inviter, invitee, sharedRelay.Endpoint, sharedRelay.RelayIdentityId);

    public async Task PairPersonasAsync(TestPersonaNode inviter, TestPersonaNode invitee, RelayEndpoint sharedRelayEndpoint, PublicIdentityId sharedRelayIdentityId)
    {
        // 1. Inviter exports invitation
        var inviteUri = await inviter.CreateInvitationAsync(sharedRelayEndpoint).ConfigureAwait(false);

        // 2. Invitee connects with invitation (1-RTT fetch PreKeyBundle + verify pinned IdentityKey + send 4-DH PreKeyMessage)
        var inviteeChannelId = await invitee.ConnectWithInvitationAsync(inviteUri).ConfigureAwait(false);

        // 3. Inviter drains and receives inbound contact request
        await inviter.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // 4. Inviter approves contact
        await inviter.ApproveContactAsync(invitee.IdentityId).ConfigureAwait(false);
        await inviter.SetContactNicknameAsync(invitee.IdentityId, invitee.DisplayName).ConfigureAwait(false);
        await invitee.SetContactNicknameAsync(inviter.IdentityId, inviter.DisplayName).ConfigureAwait(false);

        // 5. Inviter sends profile capability / initial reply to deliver Bob's DeliveryToken to Alice
        var inviterChannelId = ChannelId.DeterministicForDirect(inviter.IdentityId, invitee.IdentityId, sharedRelayIdentityId);
        await inviter.SendProfileCapabilityAsync(inviterChannelId, invitee.IdentityId).ConfigureAwait(false);

        // 6. Confirm channel activation on both sides
        await invitee.WaitForChannelStatusAsync(inviteeChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await inviter.WaitForChannelStatusAsync(inviterChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var persona in _personas)
        {
            await persona.DisposeAsync().ConfigureAwait(false);
        }
        foreach (var relay in _relays)
        {
            await relay.DisposeAsync().ConfigureAwait(false);
        }
    }
}
