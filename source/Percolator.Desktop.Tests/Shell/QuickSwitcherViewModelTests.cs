// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Shell;

using System;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.ViewModels;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Tests.Features.Chats;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

[TestFixture]
public sealed class QuickSwitcherViewModelTests
{
    private FakeConversationStateService _conversations = null!;
    private ObservableList<RelayChannelModel> _relays = null!;
    private Mock<IRelayStateService> _relayStateMock = null!;
    private FakeDialogContext _dialogContext = null!;

    private sealed class FakeDialogContext : IDialogContext<R3.Unit, QuickSwitcherItemModel?>
    {
        public R3.Unit Data => R3.Unit.Default;
        public QuickSwitcherItemModel? Result { get; private set; }
        public bool Closed { get; private set; }
        public bool Cancelled { get; private set; }
        public global::Percolator.Desktop.Common.Windowing.IWindowHandle? WindowHandle => null;

        public void Close(QuickSwitcherItemModel? result)
        {
            Result = result;
            Closed = true;
        }

        public void Cancel() => Cancelled = true;
    }

    [SetUp]
    public void SetUp()
    {
        _conversations = new FakeConversationStateService();
        _relays = new ObservableList<RelayChannelModel>();
        _relayStateMock = new Mock<IRelayStateService>();
        _relayStateMock.Setup(r => r.Relays).Returns(_relays.CreateView(r => r));
        _dialogContext = new FakeDialogContext();
    }

    [TearDown]
    public void TearDown()
    {
        _conversations.Dispose();
    }

    private QuickSwitcherViewModel CreateViewModel() =>
        new(_dialogContext, _conversations, _relayStateMock.Object);

    private RelayChannelModel AddRelay(string name, bool isLocal = false)
    {
        var relay = new RelayChannelModel(
            new PublicIdentityId(Guid.NewGuid()),
            name,
            RelayEndpoint.Parse("relay.example.test:5177"),
            isLocalRelayHost: isLocal);
        _relays.Add(relay);
        return relay;
    }

    private void AddConversation(string displayName, ConversationChannelKind kind, PublicIdentityId? relayId)
    {
        _conversations.BackingList.Add(new ConversationSummaryModel(
            conversationId: ChannelId.New(),
            peerOrGroupId: new PublicIdentityId(Guid.NewGuid()),
            displayName: displayName,
            kind: kind,
            routeType: ConversationRouteType.Relayed,
            relayId: relayId,
            lastMessageSnippet: "",
            lastActivityUtc: DateTimeOffset.UtcNow));
    }

    [Test]
    public void Constructor_PopulatesAllCandidateKinds()
    {
        var relay = AddRelay("Post Office Alpha");
        AddConversation("Bob", ConversationChannelKind.Direct, relay.RelayIdentityId);
        AddConversation("Team Standup", ConversationChannelKind.Group, relay.RelayIdentityId);

        using var vm = CreateViewModel();

        vm.FilteredItems.Should().Contain(i => i.Kind == QuickSwitcherItemKind.DirectChat && i.Title == "Bob");
        vm.FilteredItems.Should().Contain(i => i.Kind == QuickSwitcherItemKind.GroupChat && i.Title == "Team Standup");
        vm.FilteredItems.Should().Contain(i => i.Kind == QuickSwitcherItemKind.Relay && i.Title == "Post Office Alpha");
        vm.FilteredItems.Should().Contain(i => i.CommandId == QuickSwitcherViewModel.AddConnectionCommandId);
        vm.FilteredItems.Should().Contain(i => i.CommandId == QuickSwitcherViewModel.ShareInviteCommandId);
        vm.FilteredItems.Should().Contain(i => i.CommandId == QuickSwitcherViewModel.LockSessionCommandId);
    }

    [Test]
    public void Constructor_FormatsSubtitlesPerKind()
    {
        var relay = AddRelay("Post Office Alpha");
        AddConversation("Bob", ConversationChannelKind.Direct, relay.RelayIdentityId);
        AddConversation("Team Standup", ConversationChannelKind.Group, relay.RelayIdentityId);

        using var vm = CreateViewModel();

        vm.FilteredItems.Should().Contain(i =>
            i.Kind == QuickSwitcherItemKind.DirectChat && i.Subtitle == "Post Office Alpha");
        vm.FilteredItems.Should().Contain(i =>
            i.Kind == QuickSwitcherItemKind.GroupChat && i.Subtitle == "Group • Post Office Alpha");
        vm.FilteredItems.Should().Contain(i =>
            i.Kind == QuickSwitcherItemKind.Relay && i.Subtitle == "Relay Post Office");
    }

    [Test]
    public void Query_FiltersNonMatchesAndRanksPrefixFirst()
    {
        AddConversation("Bob Marley", ConversationChannelKind.Direct, null);
        AddConversation("Sob Story", ConversationChannelKind.Direct, null);
        AddConversation("Zoey", ConversationChannelKind.Direct, null);

        using var vm = CreateViewModel();
        vm.Query = "ob";

        vm.FilteredItems.Should().NotContain(i => i.Title == "Zoey");
        // "Bob Marley" matches at index 0 (prefix bonus) and outranks "Sob Story".
        vm.FilteredItems[0].Title.Should().Be("Bob Marley");
        vm.FilteredItems.Should().Contain(i => i.Title == "Sob Story");
    }

    [Test]
    public void Query_EmptyString_RestoresAllItems()
    {
        AddConversation("Bob", ConversationChannelKind.Direct, null);

        using var vm = CreateViewModel();
        var total = vm.FilteredItems.Count;

        vm.Query = "zzz";
        vm.FilteredItems.Should().BeEmpty();

        vm.Query = "";
        vm.FilteredItems.Should().HaveCount(total);
    }

    [Test]
    public void Query_IsOrderedSubsequenceNotSubstring()
    {
        AddConversation("Bob", ConversationChannelKind.Direct, null);

        using var vm = CreateViewModel();

        // "obo" is not an ordered subsequence of "Bob" → excluded.
        vm.Query = "obo";
        vm.FilteredItems.Should().NotContain(i => i.Title == "Bob");

        // "bb" is (B@0, b@2) — case-insensitive subsequence matches.
        vm.Query = "bb";
        vm.FilteredItems.Should().Contain(i => i.Title == "Bob");
    }

    [Test]
    public void MoveSelection_CommandsClampWithinBounds()
    {
        AddConversation("Bob", ConversationChannelKind.Direct, null);

        using var vm = CreateViewModel();
        vm.SelectedIndex = 0;

        vm.MoveSelectionUpCommand.Execute(null);
        vm.SelectedIndex.Should().Be(0);

        vm.MoveSelectionDownCommand.Execute(null);
        vm.SelectedIndex.Should().Be(1);

        var last = vm.FilteredItems.Count - 1;
        vm.SelectedIndex = last;
        vm.MoveSelectionDownCommand.Execute(null);
        vm.SelectedIndex.Should().Be(last);
    }

    [Test]
    public void CommitSelection_ClosesDialogWithSelectedItem()
    {
        AddConversation("Bob", ConversationChannelKind.Direct, null);

        using var vm = CreateViewModel();
        vm.Query = "Bob";
        var expected = vm.FilteredItems[0];

        vm.CommitSelectionCommand.Execute(null);

        _dialogContext.Closed.Should().BeTrue();
        _dialogContext.Result.Should().Be(expected);
        _dialogContext.Cancelled.Should().BeFalse();
    }

    [Test]
    public void CommitSelection_WithEmptyFilter_DoesNotClose()
    {
        using var vm = CreateViewModel();
        vm.Query = "nothing-matches-this";

        vm.CommitSelectionCommand.Execute(null);

        _dialogContext.Closed.Should().BeFalse();
    }

    [Test]
    public void Cancel_CancelsDialog()
    {
        using var vm = CreateViewModel();

        vm.CancelCommand.Execute(null);

        _dialogContext.Cancelled.Should().BeTrue();
        _dialogContext.Closed.Should().BeFalse();
    }

    [Test]
    public void FuzzyScore_AwardsBonuses()
    {
        // 'b' at position 0: +1 base +20 prefix +10 word-boundary = 31.
        QuickSwitcherViewModel.FuzzyScore("b", "Bob").Should().Be(31);
        // 'm' at word boundary (after space): +1 +10 = 11.
        QuickSwitcherViewModel.FuzzyScore("m", "Bob Marley").Should().Be(11);
        // 'o' mid-word, non-boundary: +1.
        QuickSwitcherViewModel.FuzzyScore("o", "Bob").Should().Be(1);
        // 'bob' consecutive: b@0 = 31, o@1 = +1+5, b@2 = +1+5 → 43.
        QuickSwitcherViewModel.FuzzyScore("bob", "Bob").Should().Be(31 + 6 + 6);
        QuickSwitcherViewModel.FuzzyScore("bx", "Bob Marley").Should().BeNull();
        QuickSwitcherViewModel.FuzzyScore("", "anything").Should().Be(0);
    }
}
