// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Features.Shell.Models;

public enum QuickSwitcherItemKind { DirectChat, GroupChat, Relay, Command }

public sealed record QuickSwitcherItemModel(
    QuickSwitcherItemKind Kind,
    string Title,
    string Subtitle,
    PublicIdentityId? RelayIdentityId = null,
    ChannelId? ChannelId = null,
    string? CommandId = null);
