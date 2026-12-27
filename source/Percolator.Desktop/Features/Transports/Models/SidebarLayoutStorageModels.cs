// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Models;

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Percolator.Domain.Identities;

/// <summary>Discriminator for <see cref="RelayRailSlotDto"/> — serialized as its name for wire compatibility.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RelayRailSlotKind>))]
public enum RelayRailSlotKind
{
    Relay = 0,
    Folder = 1
}

/// <summary>
/// JSON-serialized Left-Rail layout slot persisted per persona in the vault
/// settings store. A slot is either a root relay tile or a collapsible folder
/// containing member relays ([DESK-13]).
/// </summary>
public sealed record RelayRailSlotDto(
    RelayRailSlotKind Kind,
    Guid? RelayId,
    Guid? FolderId,
    string? FolderName,
    bool IsExpanded,
    IReadOnlyList<Guid>? MemberRelayIds);

/// <summary>Root JSON document for a persona's Left-Rail layout.</summary>
public sealed record PersonaRelayLayoutDto(IReadOnlyList<RelayRailSlotDto> Slots);

/// <summary>
/// JSON-serialized per-section conversation ordering for one
/// (persona, relay) pair on the Right Sidebar.
/// </summary>
public sealed record RelayChatOrderDto(
    IReadOnlyList<Guid> DirectChannelIds,
    IReadOnlyList<Guid> GroupChannelIds);

/// <summary>Vault app-setting key builders for sidebar layout persistence.</summary>
public static class SidebarLayoutKeys
{
    public static string Relays(PublicIdentityId personaId) =>
        $"Sidebar.Relays.{personaId.Value:N}";

    public static string Chats(PublicIdentityId personaId, PublicIdentityId relayIdentityId) =>
        $"Sidebar.Chats.{personaId.Value:N}.{relayIdentityId.Value:N}";
}
