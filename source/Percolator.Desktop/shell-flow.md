# Percolator.Desktop Shell Flow Specification

This application is strictly controlled by the QMS system found in `/source/spec`.

---

## Main Application Shell

The main application shell is a modern, responsive 3-pane desktop shell inspired by Slack and Signal, built around Sovereign Relay Post Offices (Exchanges).

### Responsive Design Principles
- **Window Geometry**:
  - Minimum supported window size: $800 \times 600\text{ px}$. Default target: $1200 \times 800\text{ px}$.

---

### 1. Left Sidebar (Relays & Navigation Rail)

Because every 1-to-1 conversation and Group V2 channel in Percolator routes through a specific cryptographic Relay Post Office (and a persona may hold distinct 1-to-1 channels with the same remote identity across different Relays), the Left Sidebar acts exclusively as a **Relay Switcher** above global connection, consent, and persona controls.

- **Top / Main Zone: Relays / Post Offices List**:
  - Displays all linked Relays (both remote post offices and locally launched Self-Hosted Relays) for the active persona.
  - Auto-selects the last active (or first linked) Relay when switching personas or launching the shell.
  - **Visual Presentation**:
    - Each Relay displays a distinct icon / avatar badge and an **aggregate unread count badge** summing unread 1-to-1 Direct Messages and Group V2 messages on that Relay.
    - **Zero Technical Clutter**: Do not show IP addresses, ports, or protocol strings in the rail list.
    - **Hover Tooltip**: Hovering over an item displays the Relay's friendly display name and status (or endpoint when no custom name is set) in a clean tooltip.
  - **Drag-and-Drop Reordering & Relay Folders**:
    - Users can drag and drop Relay icons vertically to reorder them; order is persisted per persona.
    - Users can drag one Relay onto another to create a collapsible **Relay Folder**.
    - Relays can be dragged into or out of existing folders.
    - Right-clicking a folder opens a menu to *"Rename Folder"* or *"Ungroup Folder"*.
  - **Right-Click Context Menu (Relay)**:
    - *"Relay Details"* (opens the right-anchored Inspector drawer), *"Share My Invitation"*, *"Reconnect"*, *"Remove Relay"*.
  - **Selection**: Clicking a Relay selects it, populating the Right Sidebar with that Relay's unified conversation list. Clicking the already-selected Relay toggles the Right Sidebar collapsed/open (also `Ctrl+B`); selecting a different Relay always selects and expands.
- **Bottom Zone: Connection Controls & Global Pending Requests**:
  - **Add Connection (`+`) Button**:
    - Prominently anchored above `[Pending Requests]`.
    - Clicking opens the **Add Connection Dialog**, providing tabs to connect to a peer via a `percolator://invite/...` link or register and link a Relay post office.
  - **Pending Requests Button (`[Pending Requests]`)**:
    - Anchored at the bottom of the rail, strictly positioned above the user's persona avatar, and **global across all Relays** for the active persona.
    - **UX Rationale**: Anchoring at the bottom prevents unsolicited invitation spam from occupying prime visual real estate at the top of the interface while ensuring the user never has to click through multiple Relays to notice a pending 1-to-1 request or Group V2 invite.
    - Displays a subtle badge/indicator light showing the combined count of pending inbound 1-to-1 requests and Group V2 invitations.
    - **Zero Distraction Privacy Invariant (`INV-UNSOLICITED-CONNECTION-SILENCE`, `SYS-CONTACT-CONSENT-GATE`)**: Inbound unsolicited connections, handshakes, or group invitations **must never** trigger OS toasts, audio pings, or unsolicited modal popups.
    - **Strict Isolation from Chat Lists**: Inbound unsolicited requests **must never** appear in the Right Sidebar's Direct Messages or Groups lists. They reside solely within this panel.
    - Clicking opens the **Pending Requests Panel**, displaying each incoming 1-to-1 request or Group V2 invitation with requester/inviter avatar, display name, hosting Relay badge, and cryptographic fingerprint, with options to **Accept** (switching focus to that Relay and conversation), **Reject / Decline**, or **Block** (`SYS-BLOCK-WIRE-INDISTINGUISHABILITY`).
- **Empty State (Zero Linked Relays)**:
  - When no Relays are linked to the active persona, displays a subtle dashed placeholder guiding the user to the `+` button: *"Add or host a Relay Post Office to start messaging and sharing invitations."*

---

### 2. Right Sidebar (Unified Relay Conversation List)

Displays all conversations hosted on the **currently selected Relay** in the Left Sidebar as **one unified list** mixing 1-to-1 and Group V2 conversations:

- **Filter Row**: Icon-toggle buttons above the list filter the view to **All** (default), **Direct only**, or **Groups only**. Group rows carry a small group badge on the avatar. Adjacent `+` actions open *"Connect or Share Invite on this Relay"* and *"Create Group on this Relay"*.
- **Ordering**: Conversations sort pinned-first, then by most recent activity. The row context menu offers **Pin / Unpin** (persisted per persona), **Contact / Group Info**, **Mute / Unmute Notifications**, **Clear History**, and **Delete Contact** / **Leave Group**.
- Each row shows `avatar`, `display name`, `pin indicator`, `last message snippet`, and `unread badge`.
- **Outbound-Pending Placeholders**: Displays initiated 1-to-1 invitations waiting for the remote peer's acceptance, badged *"Pending"*.
- **Strict Inbound Exclusion**: Inbound unsolicited requests **never** appear here; they reside solely in `[Pending Requests]`.
- **Empty States**:
  - *No Relay Selected*: *"Select a relay to view its channels."*
  - *All filter, no chats*: *"No conversations on this relay."*
  - *Direct filter, no chats*: *"No direct messages on this relay."*
  - *Groups filter, no chats*: *"No groups on this relay."*

---

### 3. Content Area (Conversation & Messaging Experience)

- **Header**:
  - Shows conversation display name, avatar, disappearing message timer indicator, and active status. (Every conversation is relay-routed, so no routing badge is shown.)
  - **Pending Acceptance Banner**: For outbound-pending 1-to-1 connections, displays an informational banner: *"Waiting for peer to accept connection request."*
  - The header title is not clickable; a top-right icon button (or `Ctrl+I`) toggles the **Right-Anchored Profile, Group & Relay Inspector**.
- **Empty State (Content Area)**:
  - When no conversation is selected, displays a centered welcome screen with the Percolator emblem, active persona display name, and keyboard shortcut cheatsheet (`Ctrl+K` Quick-Switcher across all Relays, `Ctrl+B` toggle conversation sidebar, `Ctrl+I` Inspector, `Ctrl+Shift+L` Lock Session).
- **Message List & Item Presentation (Placeholder)**:
  - Visual and interaction design for sent/received message bubbles (receipts, reactions, quotes, edits, tombstones) will be detailed in a dedicated design turn.
- **P2P Swarm File Transfer Surface (High-Level Plan)**:
  - **Top-of-Chat Slim Collapsible Active Swarms Strip**: Positioned directly beneath the chat header, visible *only* while locally actionable transfers exist (`PendingConsent` offer, `InFlight` / `Paused` download, or actively `Seeding` with a one-click `[Stop Seeding]` action). When multiple transfers are active, collapses into a single summary bar (e.g., *"2 Active Transfers — 1 downloading, 1 seeding"*) that expands on click. Completed (non-seeding), cancelled, and expired transfers automatically leave the top strip so the chat viewport never accumulates clutter.
  - **Late Swarm Pickup & Self-Cleaning Lifecycle**: Existing 1-to-1 or Group V2 members who want to pick up an earlier transfer later browse live offers in the Inspector Drawer's **Shared Files** section. Because Relays hold zero bulk file data on disk, swarm availability is naturally governed by seeder liveness and the channel's disappearing message timer: once zero seeders remain (or the sender stops seeding / cancels, or the disappearing timer expires), stale transfers automatically prune without requiring group-admin deletion permissions. Detailed `PieceMap` visual design will be covered in a dedicated File Transfer turn.
- **Chat Composer**:
  - Auto-expanding message text box, emoji reaction flyout, and file attachment drop-zone. Disabled when viewing an unaccepted pending connection.
- **Volatile Draft & ViewModel Caching**:
  - The desktop application maintains an in-memory `ChatDraftStateService` and an LRU cache of recently active `ChatViewModel` scopes (`SessionScopeFactory`).
  - Switching back and forth between chats or Relays is instantaneous, restoring unsent message drafts, scroll positions, and composer state from volatile memory without database re-fetching or schema pollution.

---

### 4. Right-Anchored Profile, Group & Relay Inspector Drawer

Clicking a conversation header, selecting *"View Profile"* / *"Relay Details"*, or pressing `Ctrl+I` opens a slide-over panel on the right side of the window.

- **Direct Peer Inspector**:
  - **Profile Summary**:
    - Large custom avatar (or deterministic identicon fallback).
    - Remote display name, status/bio, and copyable `PublicIdentityId` (`4a8f9c...b12e`).
  - **Disappearing Messages (`DEC-DESKTOP-DISAPPEARING-TIMER-DEFAULT`)**:
    - Shows current channel timer (*30 seconds*, *5 minutes*, *1 hour*, *1 day*, *1 week*, or *4 weeks [default]* — **no "Off" / indefinite option** in Desktop UI).
    - Changing the timer applies non-retroactively to future messages upon receipt.
  - **Notification Settings**:
    - Mute toggle with presets: *1 hour*, *8 hours*, *1 day*, *7 days*, or *Always*.
  - **Safety Numbers & Verification (`UN-CONTACT-VERIFICATION`, `SYS-KEY-CHANGE-TRUST-HALT`)**:
    - Persists Signal-style verification state (`Default`, `Verified`, `Unverified`) bound directly to the peer's pinned `IdentityKey`.
    - Compact/collapsed during ordinary TOFU chat (expandable on click), and **automatically expanded with a prominent alert** if an **Identity Key Change (`Unverified`)** occurs.
    - Displays the 60-digit numeric Safety Number fingerprint with a *"Mark as Verified"* toggle.
  - **Relay Route Telemetry**:
    - Hosting Relay display name, `RelayIdentityId` / pinned `RelaySigningPublicKey` status, and roundtrip ping.
  - **Shared Files (Deferred File Transfer Shelf)**:
    - Lists live seeded swarm transfers in this chat for late pickup, automatically expiring when zero seeders remain or the channel's disappearing timer elapses (with local *"Dismiss"* and sender *"Stop Seeding / Cancel"*).
  - **Contact Actions**:
    - *"Clear Chat History"* (deletes local messages and tombstones).
    - *"Block Contact"* (retains blocked pin state and silently drops future ingress per `SYS-BLOCK-WIRE-INDISTINGUISHABILITY`).
    - *"Delete Contact"* (purges channels, sessions, routing capabilities, profile, and contact state).

- **Group V2 Inspector**:
  - Shows Group Name, Avatar, hosting Relay pill, current SenderKey Epoch badge, Disappearing Message timer (editable by Admins, read-only for Members), **Shared Files** shelf, **Member Roster** (with Admin / Member badges; clicking a member inspects that peer), and Group actions (**Invite Member**, Admin **Evict Member**, **Leave Group**).

- **Relay Inspector**:
  - Shows Relay display name, endpoint URI, `RelayIdentityId` & pinned `RelaySigningPublicKey` fingerprint, Self-Hosted vs. Remote badge, connection status, roundtrip latency, active mailbox status for the current persona, and *"Remove Relay"*.

---

### 5. Identity Area (Bottom of Left Sidebar & Profile Drawer)

- **Compact Visual Focus**:
  - Anchored at the very bottom of the Left Sidebar.
  - Focus is placed on the local persona's **profile picture** (custom avatar or identicon).
  - Local display name is compact and truncated with an ellipsis (`...`) to preserve screen real estate.
  - **Do NOT show port status in the identity area** (personas never bind chat listener ports).
  - Clicking the profile picture opens the **Identity & Profile Drawer**, allowing the user to edit their **Display Name, Bio/Status, and Avatar** (broadcasting updates across linked Relays and active contacts) or open **Share My Invitation**.
- **Share My Invitation**:
  - Accessible from the Identity & Profile Drawer or directly from a Relay's context/header action, allowing the user to pick one of their linked Relays and export a v3 relay-pinned `percolator://invite/...` link and QR code.
- **Active Identity Switcher Flyout**:
  - The notification indicator (which illuminates when other active personas in the session have unread messages) serves as the click anchor for the **Identity Switcher Flyout**.
  - Clicking it opens a flyout listing all personas currently active in the session, showing each persona's avatar, display name, and unread badge count.
  - **Strict No-Quick-Jump Rule**: Clicking another persona switches the shell's active context to that persona (re-filtering the Left Rail Relays, Pending Requests, and Right Sidebar conversations) without jumping directly into a specific chat. Background mailbox draining and outbox workers continue running concurrently for all active personas.

---

### QMS Non-Functional Invariant: Network Stealth
- **Zero Pre-Activation Listeners & Strict Opt-In Discovery (`SYS-PRE-ACTIVATION-STEALTH`, `INV-UNSOLICITED-CONNECTION-SILENCE`)**:
  - Personas bind zero listening sockets for chat; local Kestrel listeners bind **only** when the user explicitly selects a **Self-Hosted Relay** for launch on the Startup Identity Gate (plus ephemeral transfer-scoped data channels during user-consented File Transfers).
  - Automatic Wi-Fi / local LAN multicast or broadcast peer discovery is **strictly prohibited** by default to prevent metadata leakage or network fingerprinting.

---

## Global Quick-Switcher (`Ctrl+K` / `Ctrl+P`)

- Pressing `Ctrl+K` or `Ctrl+P` opens a centered modal Command Palette searching across **all linked Relays** for the active persona:
  - 1-to-1 peers (labeled with their hosting Relay when disambiguating multi-Relay contacts).
  - Group V2 conversations.
  - Linked Relays.
  - Quick actions (*"Add Connection"*, *"Share Invitation"*, *"Lock Session"*).
- Selecting an item switches the active Relay and conversation view immediately without taking hands off the keyboard.

---

## Session Locking & Teardown (`UN-SESSION-LOCK`, `SYS-LOCK-TEARDOWN-AND-ZEROIZATION`)

- A *"Lock Session"* action (`Ctrl+Shift+L`, shell menu, or system tray) executes immediate teardown:
  - The startup unlock window re-appears in total network stealth mode and `MainWindow` closes (persisting window geometry before container disposal).
  - Session teardown stops all Self-Hosted Relay Kestrel listeners, relay drain streams, and ephemeral transfer runtimes, clears all SQLite connection pools (`SqliteConnection.ClearAllPools()`), securely zeroizes the master key in memory (`CryptographicOperations.ZeroMemory`), and disposes the Stage-2 container.
