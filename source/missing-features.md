# Missing Group V2 & Profile Capabilities Implementation Plan (`missing-features.md`)

**Prerequisite**: Green baseline (`dotnet test source/Percolator.sln --no-restore` exits `0`).
**Execution Rules**:
- Modify **only** the projects listed in each ticket's `Allowed Projects to Modify`.
- Zero optional/nullable defaults on required constructor dependencies, zero no-op production stubs, zero dead fields, zero EF migrations (pre-release hard-break schema via `GenerateCreateScript()`).
- Follow [`unit-testing.md`](file:///c:/Users/squir/source/repos/percolator/source/unit-testing.md): test only pure domain invariants, boundaries (`[TestCase]`), and state transitions — never constructors, record equality, or mock `Verify` wiring.

```mermaid
flowchart TD
    T1["FEAT-DOM-01: Domain & PluginSdk Models, Ledger Roles & Profile Fetch Port"]
    T2["FEAT-APP-01: Application GroupStateSynchronizer & Ingress Pending-Author Catch-Up"]
    T3A["FEAT-CHAT-01A: Apps.Chat Lifecycle Refactor, CommitGroupMutationAsync & Non-Contact Fan-Out Fix"]
    T3B["FEAT-CHAT-01B: Apps.Chat ChangeMemberRoleAsync, InviteGroupMemberAsync & UpdateOwnMemberProfileAsync"]
    T4["FEAT-CHAT-02: Apps.Chat GroupRosterProfileSyncService & ProfileSyncWorkflow Group Update"]
    T5["FEAT-INFRA-01: Infrastructure Protos, Wire Codec, gRPC Mappers & Transport DI"]
    T6["FEAT-INFRA-02: Infrastructure SQLite Columns & GroupRosterProfileSyncHost"]
    T7["FEAT-GATE-01: Simulator Surface Alignment & Full-Solution Gate"]

    T1 --> T2 --> T3A --> T3B --> T4 --> T5 --> T6 --> T7
```

---

### Ticket `FEAT-DOM-01` — Domain & `PluginSdk`: Ledger Mutations, `GroupMemberProfileCredential`, `IdentityProfile.ProfileRevision` & `FetchedProfileSlot`

- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.PluginSdk`, `Percolator.Domain.Tests` **ONLY**.
- **Must Compile & Pass**: `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` *(compile errors in `Apps.Chat` and `Infrastructure` from `IProfileDeliveryClient.FetchProfileAsync` are expected and resolved in `FEAT-CHAT-01A` and `FEAT-INFRA-01`)*.
- **Changes**:
  1. [`Percolator.Domain/Delivery/Hosting/GroupLedgerMutationKind.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain/Delivery/Hosting/GroupLedgerMutationKind.cs):
     - Add `ModifyRole = 7` and `ModifyMemberProfile = 8` to `enum GroupLedgerMutationKind`.
  2. [`Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs):
     - In `CreateGenesis` (right after `EMPTY_ADMIN_SET`, line 136): if `!adminUuidCiphertexts.All(activeUuidCiphertexts.Contains)`, return `DomainResult<RelayGroupLedger>.Failure(new DomainError("ADMIN_NOT_ACTIVE", "Every admin ciphertext must also be present in the active member set."))`.
     - In `CommitMutation` (lines 257–280):
       - Add `case GroupLedgerMutationKind.ModifyRole:` to the existing admin-authorized arm (`AddPending` / `DeleteMember` / `ModifyTitle` / `ModifyTimer`). Right after `EMPTY_ADMIN_SET` (line 274), if `!newAdminUuidCiphertexts.All(newActiveUuidCiphertexts.Contains)`, return `DomainResult.Failure(new DomainError("ADMIN_NOT_ACTIVE", "Every admin ciphertext must also be present in the active member set."))`.
       - Add a new arm for `case GroupLedgerMutationKind.ModifyMemberProfile:`:
         ```csharp
         if (!ActiveUuidCiphertexts.Contains(presenterAciCiphertext))
         {
             return DomainResult.Failure(new DomainError("UNAUTHORIZED_MUTATION", "Only an active member of this group may update their member profile."));
         }
         nextAdmin = AdminUuidCiphertexts;
         nextActive = ActiveUuidCiphertexts;
         nextPending = PendingUuidCiphertexts;
         break;
         ```
  3. [`Percolator.Domain/Identities/Model/IdentityProfile.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain/Identities/Model/IdentityProfile.cs):
     - Add `public uint ProfileRevision { get; private set; } = 1;`.
     - In `Rehydrate` (line 33): append optional parameter `uint profileRevision = 1`, throw `ArgumentOutOfRangeException(nameof(profileRevision))` if `profileRevision < 1`, and set `ProfileRevision = profileRevision`.
     - Add `public uint IncrementProfileRevision() => ++ProfileRevision;`.
  4. Create `Percolator.Domain/Channels/ValueObjects/GroupMemberProfileCredential.cs`:
     ```csharp
     using System.Buffers.Binary;
     using Percolator.Domain.Identities;
     using Percolator.Domain.Identities.ValueObjects;
     using Percolator.Domain.Security.Ports;
     using Percolator.Domain.Security.ValueObjects;

     namespace Percolator.Domain.Channels.ValueObjects;

     public sealed class GroupMemberProfileCredential
     {
         private static ReadOnlySpan<byte> DomainSeparator => "PercolatorGroupProfileV1"u8;
         private readonly byte[] _profileKeyBytes;
         private readonly byte[] _signatureBytes;

         public IdentityKey IdentityPublicKey { get; }
         public uint ProfileRevision { get; }
         public ReadOnlySpan<byte> ProfileKeySpan => _profileKeyBytes;
         public ReadOnlySpan<byte> CredentialSignatureSpan => _signatureBytes;

         public GroupMemberProfileCredential(
             ReadOnlySpan<byte> profileKey32,
             IdentityKey identityPublicKey,
             uint profileRevision,
             ReadOnlySpan<byte> credentialSignature64)
         {
             ArgumentNullException.ThrowIfNull(identityPublicKey);
             if (profileKey32.Length != 32) throw new ArgumentException("Profile key must be 32 bytes.", nameof(profileKey32));
             if (credentialSignature64.Length != 64) throw new ArgumentException("Credential signature must be 64 bytes.", nameof(credentialSignature64));
             if (profileRevision < 1) throw new ArgumentOutOfRangeException(nameof(profileRevision));

             _profileKeyBytes = profileKey32.ToArray();
             IdentityPublicKey = identityPublicKey;
             ProfileRevision = profileRevision;
             _signatureBytes = credentialSignature64.ToArray();
         }

         public ProfileKey CopyProfileKey() => ProfileKey.FromSpan(_profileKeyBytes);

         public static byte[] BuildSigningPayload(
             ChannelId channelId,
             PublicIdentityId memberId,
             ReadOnlySpan<byte> profileKey32,
             uint profileRevision)
         {
             var buffer = new byte[DomainSeparator.Length + 16 + 16 + 32 + 4];
             var offset = 0;
             DomainSeparator.CopyTo(buffer.AsSpan(offset)); offset += DomainSeparator.Length;
             channelId.TryWriteBytes(buffer.AsSpan(offset, 16)); offset += 16;
             memberId.ToByteArray().CopyTo(buffer.AsSpan(offset, 16)); offset += 16;
             profileKey32.CopyTo(buffer.AsSpan(offset, 32)); offset += 32;
             BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, 4), profileRevision);
             return buffer;
         }

         public static GroupMemberProfileCredential CreateSigned(
             ChannelId channelId,
             PublicIdentityId memberId,
             ReadOnlySpan<byte> profileKey32,
             IdentityKey identityPublicKey,
             ReadOnlySpan<byte> identityPrivateKey32,
             uint profileRevision,
             ICryptoEngine cryptoEngine)
         {
             ArgumentNullException.ThrowIfNull(cryptoEngine);
             var payload = BuildSigningPayload(channelId, memberId, profileKey32, profileRevision);
             var sig = cryptoEngine.SignEd25519(identityPrivateKey32, payload);
             return new GroupMemberProfileCredential(profileKey32, identityPublicKey, profileRevision, sig);
         }

         public bool VerifySignature(ChannelId channelId, PublicIdentityId memberId, ICryptoEngine cryptoEngine)
         {
             ArgumentNullException.ThrowIfNull(cryptoEngine);
             var payload = BuildSigningPayload(channelId, memberId, _profileKeyBytes, ProfileRevision);
             return cryptoEngine.VerifyEd25519Signature(IdentityPublicKey, payload, _signatureBytes);
         }
     }
     ```
  5. [`Percolator.Domain/Channels/Model/ChannelMember.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain/Channels/Model/ChannelMember.cs) & [`GroupChannel.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain/Channels/Model/GroupChannel.cs):
     - On `ChannelMember`: add `public GroupMemberProfileCredential? ProfileCredential { get; private set; }`. Append optional parameter `GroupMemberProfileCredential? profileCredential = null` to constructor (`ProfileCredential = state is MembershipState.Active ? profileCredential : null;`). Clear `ProfileCredential = null;` inside `MarkInvited`, `MarkDeclined`, and `MarkExpired`. Add `internal DomainResult SetProfileCredential(GroupMemberProfileCredential? credential)` (returns `InvalidTransition(nameof(SetProfileCredential))` if `!IsActive`, else assigns `ProfileCredential = credential`).
     - On `GroupChannel.CreateGenesis` (line 67): append optional `GroupMemberProfileCredential? creatorProfileCredential = null` and pass it to `new ChannelMember(creatorId, ChannelRole.Admin, new MembershipState.Active(...), creatorProfileCredential)`.
     - On `GroupChannel.PromotePendingMember` (line 236): append optional `GroupMemberProfileCredential? profileCredential = null`; after `member.Activate(...)` succeeds, call `member.SetProfileCredential(profileCredential)`.
     - Add on `GroupChannel`:
       ```csharp
       public DomainResult UpdateMemberProfileCredential(
           PublicIdentityId actorId,
           GroupMemberProfileCredential credential,
           IDateTimeProvider timeProvider)
       {
           ArgumentNullException.ThrowIfNull(credential);
           if (!_membersById.TryGetValue(actorId, out var member) || !member.IsActive)
           {
               return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel members can update their profile credential."));
           }

           member.SetProfileCredential(credential);
           CurrentEpoch = CurrentEpoch.Next();
           LastActivityUtc = timeProvider.UtcNow;
           return DomainResult.Success();
       }
       ```
       *(Always increments `CurrentEpoch` so `ProfileKey` rotations commit cleanly.)*
     - On `GroupChannel.Rebase` (line 546): right before `_members.Clear()`, capture `var previousCredentials = _members.Where(m => m.IsActive && m.ProfileCredential != null).ToDictionary(m => m.Id, m => m.ProfileCredential!);`. Inside the `foreach (var member in rosterList)` loop, if `member.IsActive && member.ProfileCredential == null && previousCredentials.TryGetValue(member.Id, out var prevCred)`, call `member.SetProfileCredential(prevCred)`.
  6. [`Percolator.PluginSdk/Profiles/IProfilePorts.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.PluginSdk/Profiles/IProfilePorts.cs#L127-L133):
     - Add `public readonly record struct FetchedProfileSlot(ProfileCiphertextPackage Package, uint HostedRevision);`.
     - Change `IProfileDeliveryClient.FetchProfileAsync` signature to `ValueTask<DomainResult<FetchedProfileSlot>> FetchProfileAsync(Uri? endpointUri, BlindedProfileLocator locator, CancellationToken ct = default);`. *(Do not edit `ProfileCiphertextPackage.cs`.)*
  7. Create `Percolator.PluginSdk/Events/GroupRosterSynchronizedApplicationEvent.cs`:
     - `public sealed record GroupRosterSynchronizedApplicationEvent(ChannelId ChannelId, PublicIdentityId LocalOwnerId, EpochNumber Epoch, DateTimeOffset OccurredAtUtc) : IApplicationEvent;`
  8. **Tests**:
     - [`Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain.Tests/Delivery/RelayGroupLedgerTests.cs): verify any existing test passing disjoint `admin` and `active` sets is updated so `admin ⊆ active`; add `[TestCase]` tests for `ModifyRole`, `ADMIN_NOT_ACTIVE`, and `ModifyMemberProfile` (active member succeeds and ignores caller role sets; pending/outsider fails `UNAUTHORIZED_MUTATION`).
     - [`Percolator.Domain.Tests/Channels/GroupChannelTests.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Domain.Tests/Channels/GroupChannelTests.cs): add tests for promoted-admin `InviteMember` + creator `RemoveMember`, `UpdateMemberProfileCredential`, `Rebase` credential preservation, and `GroupMemberProfileCredential` sign/verify tamper rejection.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.

---

### Ticket `FEAT-APP-01` — Application: `RosterEntry` Credential, `GroupStateSynchronizer` & Ingress Pending-Author Catch-Up

- **Dependencies**: `FEAT-DOM-01`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests` **ONLY**.
- **Must Compile & Pass**: `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore`.
- **Changes**:
  1. [`Percolator.Application/Ports/IGroupWireCodec.cs:29-34`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ports/IGroupWireCodec.cs#L29-L34):
     - Append optional parameter `GroupMemberProfileCredential? ProfileCredential = null` to `RosterEntry`.
  2. Create `Percolator.Application/Ports/IGroupStateSynchronizer.cs`:
     ```csharp
     public interface IGroupStateSynchronizer
     {
         ValueTask<DomainResult> ReconcileFromRelayAsync(
             ChannelId channelId,
             PublicIdentityId localOwnerId,
             CancellationToken ct = default);
     }
     ```
  3. Create `Percolator.Application/Groups/GroupStateSynchronizer.cs` and register `services.AddScoped<IGroupStateSynchronizer, GroupStateSynchronizer>();` in [`ApplicationServiceCollectionExtensions.AddPercolatorApplication`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs):
     - Extract and unify the relay-reconcile logic from [`GroupLifecycleService.cs:1081-1156`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs#L1081-L1156), [`1206-1325`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs#L1206-L1325), and [`1353-1379`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs#L1353-L1379).
     - Exact constructor:
       ```csharp
       public GroupStateSynchronizer(
           IChannelRepository channelRepo,
           IGroupCredentialsRepository credentialsRepo,
           IAnonymousGroupRelayClient relayClient,
           IGroupWireCodec wireCodec,
           IRelayDirectory relayDirectory,
           IAuthCredentialStore authCredentialStore,
           IRelayAuthCredentialClient authCredentialClient,
           IZkProofEngine proofEngine,
           GroupSendEndorsementCoordinator endorsementCoordinator,
           IDateTimeProvider timeProvider,
           IEventPublisher eventPublisher)
       ```
     - Behavior of `ReconcileFromRelayAsync(ChannelId channelId, PublicIdentityId localOwnerId, CancellationToken ct)`:
       1. Load `group = await _channelRepo.GetGroupByIdAsync(channelId, ct)` (`CHANNEL_NOT_FOUND` if null) and `credentials = await _credentialsRepo.GetAsync(channelId, ct)` (`CREDENTIALS_NOT_FOUND` if `credentials is null || credentials.LocalBlobKey is null || group.RelayEndpoint is null`).
       2. Check `_relayDirectory.ListAsync(ct)` for an entry with `entry.Endpoint == group.RelayEndpoint && entry.EnabledOwnerIdentityIds.Contains(localOwnerId)` (`RELAY_NOT_LINKED` if missing). Compute `ulong redemptionTime = (ulong)(_timeProvider.UtcNow.ToUnixTimeSeconds() / 86400) * 86400;`, load or issue `CachedAuthCredential` via `_authCredentialStore` / `_authCredentialClient.IssueAuthCredentialAsync` + `_proofEngine.ReceiveAuthCredential`, and create `ZkPresentationBytes` via `using var masterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span); var presentation = _proofEngine.PresentAuthCredential(credential.Credential, credential.ServerPublicParams, masterKeyCopy);`.
       3. Call `var fetchResult = await _relayClient.FetchGroupStateAsync(channelId, group.RelayEndpoint, presentation, ct);` (return `DomainResult.Failure(fetchResult.Error)` on failure).
       4. If `snapshot.Revision.Value <= group.CurrentEpoch.Value`, call `TryIngestEndorsementsAsync(channelId, localOwnerId, snapshot.GroupSendEndorsements, credential.ServerPublicParams, ct)` (best-effort swallow non-cancellation exceptions) and return `DomainResult.Success()`.
       5. Capture `preRebaseActiveMemberIds = group.ActiveMembers.Select(m => m.Id).ToHashSet();`, call `_wireCodec.DecryptRoster(snapshot.EncryptedStateBlob, credentials.LocalBlobKey, channelId, snapshot.Revision)`, build `ChannelMember` list passing `entry.ProfileCredential` when `entry.MembershipStatus == RosterMembershipStatus.Active` (make `public static IReadOnlyList<ChannelMember> BuildMembersFromRoster(IReadOnlyList<RosterEntry> entries, PublicIdentityId fallbackInviterId, IDateTimeProvider timeProvider)` reusable by `Apps.Chat`), and call `group.Rebase(snapshot.Revision, members, _timeProvider, title, updateDisappearingTimer: true, disappearingMessageTimerSeconds: disappearingMessageTimerSeconds)`.
       6. Publish `GroupMemberRemovedApplicationEvent` for each ID in `preRebaseActiveMemberIds` missing from post-rebase `group.ActiveMembers`.
       7. Save `credentials.UpdateEpoch(snapshot.Revision)`, `await _credentialsRepo.SaveAsync(credentials, ct)`, `await _channelRepo.SaveGroupAsync(group, ct)`, call `TryIngestEndorsementsAsync(...)`, publish `new GroupRosterSynchronizedApplicationEvent(channelId, localOwnerId, snapshot.Revision, _timeProvider.UtcNow)`, and return `DomainResult.Success()`.
  4. [`Percolator.Application/Ingress/InboundIngressPipeline.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application/Ingress/InboundIngressPipeline.cs):
     - Append `IGroupStateSynchronizer groupStateSynchronizer` as the **last (21st)** constructor parameter (line 73).
     - In `ProcessGroupAsync` (lines 605–613): if `groupChannel != null && groupChannel.ActiveMembers.Any(m => m.Id == group.RecipientIdentityId) && !groupChannel.ActiveMembers.Any(m => m.Id == group.AuthorIdentityId) && groupChannel.PendingMembers.Any(m => m.Id == group.AuthorIdentityId)`, call `await _groupStateSynchronizer.ReconcileFromRelayAsync(group.ChannelId, group.RecipientIdentityId, ct)` once and reload `groupChannel = await _channelRepository.GetGroupByIdAsync(group.ChannelId, ct)` before returning `UNAUTHORIZED_GROUP`.
  5. **Tests**:
     - [`Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs:110-130`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Application.Tests/Ingress/AppHostPipelineTests.cs#L110-L130): add a nested `FakeGroupStateSynchronizer : IGroupStateSynchronizer` (`public Func<ChannelId, PublicIdentityId, ValueTask<DomainResult>>? OnReconcile { get; set; }`, `public int CallCount { get; private set; }`) and pass it as the 21st argument to `new InboundIngressPipeline(...)`.
     - Add 1 test in `AppHostPipelineTests` asserting `ProcessGroupAsync` calls `FakeGroupStateSynchronizer` and succeeds when `AuthorIdentityId` transitions from `Invited` to `Active` on reconcile, and makes `0` reconcile calls when `AuthorIdentityId` is not in `PendingMembers`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.

---

### Ticket `FEAT-CHAT-01A` — `Apps.Chat` Lifecycle Refactor: `FetchedProfileSlot` Alignment, `CommitGroupMutationAsync` & Non-Contact Fan-Out Fix

- **Dependencies**: `FEAT-APP-01`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**.
- **Must Compile & Pass**: `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore`.
- **Changes**:
  1. **Align `FetchedProfileSlot` & `FakeGroupWireCodec`**:
     - [`Percolator.Apps.Chat.Tests/TestDoubles/FakeProfileDeliveryClient.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat.Tests/TestDoubles/FakeProfileDeliveryClient.cs): keep `public Dictionary<BlindedProfileLocator, ProfileCiphertextPackage> HostedProfiles { get; } = new();`, add `public Dictionary<BlindedProfileLocator, uint> HostedRevisions { get; } = new();` (populated in `UploadProfileAsync` via `HostedRevisions[locator] = revision;`), and update `FetchProfileAsync` to return `DomainResult<FetchedProfileSlot>.Success(new FetchedProfileSlot(package, HostedRevisions.GetValueOrDefault(locator, 1u)))`.
     - [`Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs:318-326`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs#L318-L326): pass `fetchResult.Value.Package` to `_profileManager.DecryptProfile(...)`.
     - [`Percolator.Apps.Chat.Tests/TestDoubles/GroupLifecycleTestDoubles.cs:163-231`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat.Tests/TestDoubles/GroupLifecycleTestDoubles.cs#L163-L231) (`FakeGroupWireCodec`): in `EncryptRoster`, write `bool hasCred = member.IsActive && member.ProfileCredential is not null;` followed by `ProfileKeySpan` (32B), `IdentityPublicKey.Span` (32B), `ProfileRevision` (`uint`), and `CredentialSignatureSpan` (64B) when `true`; in `DecryptRoster`, read them back into `GroupMemberProfileCredential?` and pass to `new RosterEntry(memberId, role, status, invitedBy, cred)`.
  2. **Refactor [`GroupLifecycleService.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs)**:
     - Remove the 4 dead session-bootstrap constructor parameters/fields (`IRatchetSessionRepository`, `IPreKeyBundleProvider`, `IHandshakeInitiator`, `IPeerDeviceRegistrationStore`) and private `EnsurePairwiseSessionAsync`.
     - Append 2 required constructor parameters: `ILocalIdentityKeyStore localIdentityKeyStore` and `IGroupStateSynchronizer groupStateSynchronizer`.
     - Delete private `ReconcileCommittedStateFromRelayAsync`, `ReconcileFromRelayAsync`, and `BuildMembersFromRoster` (use `GroupStateSynchronizer.BuildMembersFromRoster` and `_groupStateSynchronizer.ReconcileFromRelayAsync(channelId, localOwnerId, ct)`).
     - Rewrite `FanOutGroupChangeAsync` (lines 1158–1193) to send **one** account-level payload per active co-member (zero `_peerContactRepo` lookup, zero per-device loop):
       ```csharp
       foreach (var member in group.ActiveMembers)
       {
           if (member.Id == senderId) continue;
           var outboundContext = new OutboundPayloadContext(
               group.Id, senderId, member.Id, default(DeviceId), AppId.Chat, payloadBytes, DeliveryRoute.RelayedOneToOne);
           await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
       }
       ```
     - Extract private `SendGroupInvitationPairwiseAsync(DirectChannel directChannel, PublicIdentityId inviterId, PublicIdentityId inviteeId, GroupInvitationDto dto, CancellationToken ct)` sending **one** account-level `OutboundPayloadContext(directChannel.Id, inviterId, inviteeId, default(DeviceId), AppId.Chat, envelopeBytes, DeliveryRoute.RelayedOneToOne)` via `_payloadSender.SendPayloadAsync`, replacing lines 217–277 in `CreateGroupAsync`.
     - Extract private `CommitGroupMutationAsync(ChannelId channelId, PublicIdentityId actorId, GroupLedgerMutationKind kind, Func<GroupChannel, DomainResult> mutate, bool allowNoOpWhenEpochUnchanged, CancellationToken ct)` returning `Task<DomainResult<(GroupChannel? CommittedGroup, SignedGroupChangeBytes? SignedChange)>>` (encapsulating `MaxEpochConflictRetries`, `_groupStateSynchronizer.ReconcileFromRelayAsync` on `EPOCH_CONFLICT`, `SaveGroupAsync`, `credentials.UpdateEpoch`, `TryIngestEndorsementsAsync`, and `DrainDomainEventsAsync`), and refactor `EvictGroupMemberAsync`, `RenameGroupAsync`, and `SetGroupDisappearingTimerAsync` onto it.
  3. **Update [`GroupLifecycleServiceTests.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs)**:
     - Remove `_ratchetSessionRepo`, `_preKeyBundleProvider`, `_handshakeInitiator`, `_deviceRegistrationStore` (and line 177 `_preKeyBundleProvider.BundleToReturn = ...`) from `GroupLifecycleServiceTests`, and pass `new InMemoryLocalIdentityKeyStore()` and `new GroupStateSynchronizer(_channelRepo, _credentialsRepo, _relayClient, _wireCodec, _relayDirectory, _authCredentialStore, _authCredentialClient, _proofEngine, endorsementCoordinator, _timeProvider, _eventPublisher)` into `new GroupLifecycleService(...)` at line 73.
     - Add 1 test verifying `FanOutGroupChangeAsync` dispatches a single account-level `GroupChange` envelope to a non-contact active co-member (with zero entries in `IPeerContactRepository`).
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `FEAT-CHAT-01B` — `Apps.Chat` New Lifecycle Commands: `ChangeMemberRoleAsync`, `InviteGroupMemberAsync`, `UpdateOwnMemberProfileAsync` & Credential Signing

- **Dependencies**: `FEAT-CHAT-01A`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**.
- **Must Compile & Pass**: `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore`.
- **Changes**:
  1. [`GroupCommands.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Groups/GroupCommands.cs), [`IGroupLifecycleService.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Groups/IGroupLifecycleService.cs), & [`FakeGroupLifecycleService.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat.Tests/TestDoubles/FakeGroupLifecycleService.cs):
     - Add commands:
       - `public sealed record ChangeGroupMemberRoleCommand(ChannelId ChannelId, PublicIdentityId ActorId, PublicIdentityId TargetMemberId, ChannelRole NewRole);`
       - `public sealed record InviteGroupMemberCommand(ChannelId ChannelId, PublicIdentityId ActorId, PublicIdentityId InviteeId, ChannelRole Role = ChannelRole.Member);`
       - `public sealed record UpdateOwnGroupProfileCommand(ChannelId ChannelId, PublicIdentityId ActorId);`
     - Add methods to `IGroupLifecycleService` (and stub in `FakeGroupLifecycleService`, recording `UpdateOwnProfileCallCount`):
       - `ValueTask<DomainResult> ChangeMemberRoleAsync(ChangeGroupMemberRoleCommand command, CancellationToken ct = default);`
       - `ValueTask<DomainResult<InvitationId>> InviteGroupMemberAsync(InviteGroupMemberCommand command, CancellationToken ct = default);`
       - `ValueTask<DomainResult> UpdateOwnMemberProfileAsync(UpdateOwnGroupProfileCommand command, CancellationToken ct = default);`
  2. [`GroupLifecycleService.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs):
     - Add private helper:
       ```csharp
       private async Task<GroupMemberProfileCredential?> TryBuildLocalProfileCredentialAsync(
           ChannelId channelId, PublicIdentityId ownerId, CancellationToken ct)
       {
           using var privKey = await _localIdentityKeyStore.GetIdentityPrivateKeyAsync(ownerId, ct).ConfigureAwait(false);
           var pubKey = await _localIdentityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct).ConfigureAwait(false);
           using var profileKey = await _localIdentityKeyStore.GetProfileKeyAsync(ownerId, ct).ConfigureAwait(false);
           if (privKey is null || pubKey is null || profileKey is null) return null;

           var profile = await _identityProfileRepo.GetByIdAsync(ownerId, ct).ConfigureAwait(false);
           var revision = profile?.ProfileRevision ?? 1u;
           return GroupMemberProfileCredential.CreateSigned(
               channelId, ownerId, profileKey.Span, pubKey, privKey.Span, revision, _cryptoEngine);
       }
       ```
     - In `CreateGroupAsync`: pass `creatorProfileCredential: await TryBuildLocalProfileCredentialAsync(channelId, command.CreatorId, ct)` to `GroupChannel.CreateGenesis(...)`, and after `DrainDomainEventsAsync` publish `new GroupRosterSynchronizedApplicationEvent(channelId, command.CreatorId, group.CurrentEpoch, _timeProvider.UtcNow)`.
     - In `AcceptGroupInvitationAsync`: pass `profileCredential: await TryBuildLocalProfileCredentialAsync(invitation.TargetGroupChannelId, command.AccepterId, ct)` to `group.PromotePendingMember(...)`, and after `DrainDomainEventsAsync` publish `new GroupRosterSynchronizedApplicationEvent(invitation.TargetGroupChannelId, command.AccepterId, committedGroup.CurrentEpoch, _timeProvider.UtcNow)`.
     - **`ChangeMemberRoleAsync`**: delegate to `CommitGroupMutationAsync(command.ChannelId, command.ActorId, GroupLedgerMutationKind.ModifyRole, g => g.ChangeMemberRole(command.ActorId, command.TargetMemberId, command.NewRole, _timeProvider), allowNoOpWhenEpochUnchanged: true, ct)`; if `SignedChange is not null`, call `FanOutGroupChangeAsync(CommittedGroup!, command.ActorId, SignedChange, ct)` (do **not** invalidate `SenderKey`).
     - **`InviteGroupMemberAsync`**:
       1. Load `credentials = await _credentialsRepo.GetAsync(command.ChannelId, ct)` (`CREDENTIALS_NOT_FOUND` if null).
       2. Load `directChannel = await _channelRepo.GetDirectByPeerAsync(command.ActorId, command.InviteeId, ct)` (`DIRECT_CHANNEL_REQUIRED` if null).
       3. Load `contact = await _peerContactRepo.GetByPeerIdAsync(command.ActorId, command.InviteeId, ct)`; if `contact?.TrustLevel == PeerTrustLevel.Blocked`, return `PEER_BLOCKED`.
       4. Call `CommitGroupMutationAsync(command.ChannelId, command.ActorId, GroupLedgerMutationKind.AddPending, g => g.InviteMember(command.ActorId, command.InviteeId, command.Role, _timeProvider), allowNoOpWhenEpochUnchanged: false, ct)`.
       5. Call `FanOutGroupChangeAsync(committedGroup, command.ActorId, signedChange, ct)`.
       6. Build `var invitationId = InvitationId.New();` and `new GroupInvitationDto(invitationId, command.ChannelId, committedGroup.Name, committedGroup.RelayEndpoint!.Value, (ulong)(_timeProvider.UtcNow + InvitationTtl).ToUnixTimeMilliseconds(), committedGroup.Members.Where(m => m.IsActive || m.IsInvited).Select(m => m.Id).ToArray(), credentials.MasterKey.Span.ToArray(), credentials.PublicParams.Span.ToArray(), committedGroup.CurrentEpoch.Value)` and send via `SendGroupInvitationPairwiseAsync(directChannel, command.ActorId, command.InviteeId, dto, ct)`. Return `DomainResult<InvitationId>.Success(invitationId)`.
     - **`UpdateOwnMemberProfileAsync`**: build `cred = await TryBuildLocalProfileCredentialAsync(command.ChannelId, command.ActorId, ct)` (`PROFILE_KEYS_MISSING` if null), call `CommitGroupMutationAsync(command.ChannelId, command.ActorId, GroupLedgerMutationKind.ModifyMemberProfile, g => g.UpdateMemberProfileCredential(command.ActorId, cred, _timeProvider), allowNoOpWhenEpochUnchanged: false, ct)`, and call `FanOutGroupChangeAsync`.
  3. **Tests (`GroupLifecycleServiceTests.cs`)**:
     - Add tests for: (a) `ChangeMemberRoleAsync` commits `ModifyRole` without `SenderKey` invalidation, (b) `InviteGroupMemberAsync` fails fast with `DIRECT_CHANNEL_REQUIRED` before touching relay when no 1:1 `DirectChannel` exists, and commits `AddPending` + fans out `GroupChange` + sends `GroupInvitationDto` when a `DirectChannel` exists, and (c) `UpdateOwnMemberProfileAsync` commits `ModifyMemberProfile` with a verifiable signed `GroupMemberProfileCredential`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `FEAT-CHAT-02` — `Apps.Chat` Profiles: `GroupRosterProfileSyncService` & `ProfileSyncWorkflow` Group Update

- **Dependencies**: `FEAT-CHAT-01B`.
- **Allowed Projects to Modify**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**.
- **Must Compile & Pass**: `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore`.
- **Changes**:
  1. Create `Percolator.Apps.Chat/Features/Profiles/GroupRosterProfileSyncService.cs` (`public interface IGroupRosterProfileSyncService` + `public sealed class GroupRosterProfileSyncService`) and register `services.AddScoped<IGroupRosterProfileSyncService, GroupRosterProfileSyncService>();` in [`ServiceCollectionExtensions.AddChatApp`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/DependencyInjection/ServiceCollectionExtensions.cs):
     - Exact constructor:
       ```csharp
       public GroupRosterProfileSyncService(
           IChannelRepository channelRepo,
           IRelayDirectory relayDirectory,
           IPeerContactRepository peerContactRepo,
           IPeerDeviceRegistrationStore deviceRegistrationStore,
           IPeerProfileRepository peerProfileRepo,
           IProfileDeliveryClient profileDeliveryClient,
           IProfileManager profileManager,
           IBlobStorageService blobStorage,
           ICryptoEngine cryptoEngine,
           IDateTimeProvider timeProvider,
           ILogger<GroupRosterProfileSyncService> logger)
       ```
     - `public async ValueTask SyncGroupMemberProfilesAsync(ChannelId channelId, PublicIdentityId localOwnerId, CancellationToken ct = default)`:
       1. `var group = await _channelRepo.GetGroupByIdAsync(channelId, ct);` If `group?.RelayEndpoint is null`, return.
       2. `var linkedRelays = (await _relayDirectory.ListAsync(ct)).Where(r => r.EnabledOwnerIdentityIds.Contains(localOwnerId)).Select(r => r.Endpoint).ToArray();`
       3. If `TrustedEndpointValidator.Validate(group.RelayEndpoint.Value, group.RelayEndpoint, linkedRelays) != EndpointValidationResult.AllowedTrusted`, return.
       4. `var relayUri = group.RelayEndpoint.ToUri();`
       5. For each `member` in `group.ActiveMembers` where `member.Id != localOwnerId && member.ProfileCredential is { } cred`:
          - If `!cred.VerifySignature(group.Id, member.Id, _cryptoEngine)`, log warning and `continue`.
          - `var pinnedKey = (await _peerContactRepo.GetByPeerIdAsync(localOwnerId, member.Id, ct))?.PrimaryPublicKey ?? await _deviceRegistrationStore.GetIdentityKeyAsync(member.Id, ct);` If `pinnedKey is not null && !pinnedKey.Equals(cred.IdentityPublicKey)`, log warning and `continue`.
          - `var cached = await _peerProfileRepo.GetByPeerIdAsync(member.Id, ct);` If `cached is not null && cached.Revision >= cred.ProfileRevision`, `continue`.
          - `using var profileKey = cred.CopyProfileKey(); var locator = BlindedProfileLocator.Derive(cred.IdentityPublicKey, profileKey, _cryptoEngine);`
          - `var fetchResult = await _profileDeliveryClient.FetchProfileAsync(relayUri, locator, ct);` If `fetchResult.IsFailure`, `continue`.
          - `uint minRevision = Math.Max(cached?.Revision ?? 0u, cred.ProfileRevision); uint hostedRevision = fetchResult.Value.HostedRevision;` If `hostedRevision < minRevision`, log warning and `continue`.
          - `var decryptResult = _profileManager.DecryptProfile(fetchResult.Value.Package, profileKey, _cryptoEngine, expectedRevision: hostedRevision);` If `decryptResult.IsFailure || decryptResult.Value.Revision != hostedRevision`, log warning and `continue`.
          - `var decrypted = decryptResult.Value;`
          - `await _peerProfileRepo.SaveAsync(new PeerProfileRecord(member.Id, decrypted.DisplayName, decrypted.StatusBio, decrypted.AvatarReference, hostedRevision, _timeProvider.UtcNow), ct);`
          - `await _peerProfileRepo.SaveSourceSnapshotAsync(new PeerProfileSourceSnapshot(member.Id, group.RelayEndpoint.Value, ProfileSourceType.Relay, decrypted, locator, _timeProvider.UtcNow), ct: ct);`
          - If `decrypted.AvatarReference is { } avatarRef` and (`string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri)` || `TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, group.RelayEndpoint, linkedRelays) == EndpointValidationResult.AllowedTrusted`), call `await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct)` inside `try { ... } catch (Exception ex) when (ex is not OperationCanceledException) { }`.
  2. [`Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs):
     - Append required `IGroupLifecycleService groupLifecycleService` before `ILogger<ProfileSyncWorkflow>` (and pass `new FakeGroupLifecycleService()` in [`ProfileSyncWorkflowTests.cs:42`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Apps.Chat.Tests/Features/Profiles/ProfileSyncWorkflowTests.cs#L42)).
     - At the end of `BroadcastProfileToActiveContactsAsync` (before `return DomainResult<int>.Success(sentCount);`): iterate `await _channelRepository.GetAllGroupsForOwnerAsync(ownerId, ct)` where `group.ActiveMembers.Any(m => m.Id == ownerId)` and `group.RelayEndpoint is not null`, calling `var groupRes = await _groupLifecycleService.UpdateOwnMemberProfileAsync(new UpdateOwnGroupProfileCommand(group.Id, ownerId), ct); if (groupRes.IsSuccess) sentCount++;`.
  3. **Tests**:
     - Create `Percolator.Apps.Chat.Tests/Features/Profiles/GroupRosterProfileSyncServiceTests.cs` testing: (a) valid non-contact co-member profile decrypt + avatar download with zero `DirectChannel`/`PeerMailboxRoutingCapability` created, (b) tampered `CredentialSignature` rejected, (c) mismatched pinned `IdentityKey` rejected, and (d) `HostedRevision < minRevision` rollback rejected.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `FEAT-INFRA-01` — Infrastructure Wire & Transport: Protos, `ProtobufGroupWireCodec`, `GrpcProfileDeliveryClient` & Transport DI

- **Dependencies**: `FEAT-CHAT-02`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests` **ONLY**.
- **Must Compile & Pass**: `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore`.
- **Changes**:
  1. [`Percolator.Infrastructure/Protos/anonymous_group.proto:14-22`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Protos/anonymous_group.proto#L14-L22):
     - Add `GROUP_MUTATION_ACTION_MODIFY_ROLE = 7;` and `GROUP_MUTATION_ACTION_MODIFY_MEMBER_PROFILE = 8;` to `enum GroupMutationAction`.
  2. [`AnonymousGroupRelayEndpoint.cs:284-295`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs#L284-L295) & [`GrpcAnonymousGroupRelayClient.cs:197-208`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Transport/GrpcAnonymousGroupRelayClient.cs#L197-L208):
     - Map `GroupMutationAction.ModifyRole` ↔ `GroupLedgerMutationKind.ModifyRole` and `GroupMutationAction.ModifyMemberProfile` ↔ `GroupLedgerMutationKind.ModifyMemberProfile`.
  3. [`Percolator.Infrastructure/Protos/group_wire.proto:23-28`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Protos/group_wire.proto#L23-L28) & [`ProtobufGroupWireCodec.cs:58-135`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Serialization/ProtobufGroupWireCodec.cs#L58-L135):
     - Add fields to `GroupRosterEntry`: `bytes profile_key = 5;`, `bytes identity_public_key = 6;`, `uint32 profile_revision = 7;`, `bytes credential_signature = 8;`.
     - In `EncryptRoster`: when `member.IsActive && member.ProfileCredential is { } cred`, set `entry.ProfileKey = ByteString.CopyFrom(cred.ProfileKeySpan)`, `entry.IdentityPublicKey = ByteString.CopyFrom(cred.IdentityPublicKey.Span)`, `entry.ProfileRevision = cred.ProfileRevision`, `entry.CredentialSignature = ByteString.CopyFrom(cred.CredentialSignatureSpan)`.
     - In `DecryptRoster`: construct `new GroupMemberProfileCredential(e.ProfileKey.Span, IdentityKey.FromSpan(e.IdentityPublicKey.Span), Math.Max(1u, e.ProfileRevision), e.CredentialSignature.Span)` when `FromWireStatus(e.MembershipStatus) == RosterMembershipStatus.Active && e.ProfileKey.Length == 32 && e.IdentityPublicKey.Length == 32 && e.CredentialSignature.Length == 64` (else `null`) and pass to `new RosterEntry(...)`.
  4. [`Percolator.Infrastructure/Transport/GrpcProfileDeliveryClient.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Transport/GrpcProfileDeliveryClient.cs):
     - Update `FetchProfileAsync` (lines 35–83) and `BatchFetchProfilesAsync` (lines 193–222) to return `DomainResult<FetchedProfileSlot>` (`new FetchedProfileSlot(package, response.Revision)`).
  5. [`Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs:332`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs#L332):
     - Add `services.AddScoped<IGroupStateSynchronizer, Percolator.Application.Groups.GroupStateSynchronizer>();` right beside `services.AddScoped<IInboundIngressPipeline, InboundIngressPipeline>();` in `AddTransportInfrastructure()`.
  6. **Tests**:
     - [`Transport/GrpcProfileDeliveryClientTests.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/GrpcProfileDeliveryClientTests.cs): unwrap `.Value.Package` and assert `.Value.HostedRevision`.
     - [`Transport/Endpoints/AnonymousGroupRelayEndpointTests.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Transport/Endpoints/AnonymousGroupRelayEndpointTests.cs): ensure any test role sets satisfy `admin ⊆ active`; add `[TestCase]`s for `GroupMutationAction.ModifyRole` and `GroupMutationAction.ModifyMemberProfile`.
     - [`Serialization/ProtobufGroupWireCodecTests.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Serialization/ProtobufGroupWireCodecTests.cs): assert `GroupMemberProfileCredential` round-trips for `Active` members and is omitted for `Invited` members.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore` exits `0`.

---

### Ticket `FEAT-INFRA-02` — Infrastructure Persistence & Event Worker: SQLite Columns & `GroupRosterProfileSyncHost`

- **Dependencies**: `FEAT-INFRA-01`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests` **ONLY**.
- **Must Compile & Pass**: `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore`.
- **Changes**:
  1. [`Percolator.Infrastructure/Persistence/Entities/ChannelEntities.cs:20-29`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Entities/ChannelEntities.cs#L20-L29), [`PercolatorDbContext.cs:301-311`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/PercolatorDbContext.cs#L301-L311), & [`SqliteChannelRepository.cs:285-339`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Repositories/SqliteChannelRepository.cs#L285-L339):
     - Add properties to `ChatChannelMemberEntity` (`PercolatorDbContext` auto-maps PascalCase to `snake_case`):
       ```csharp
       public byte[]? MemberProfileKey { get; set; }
       public byte[]? MemberIdentityPublicKey { get; set; }
       public uint? MemberProfileRevision { get; set; }
       public byte[]? MemberProfileSignature { get; set; }
       ```
     - In `PercolatorDbContext` (`ChatChannelMemberEntity` block, line 301): add `entity.Property(e => e.MemberProfileKey).HasColumnType("BLOB"); entity.Property(e => e.MemberIdentityPublicKey).HasColumnType("BLOB"); entity.Property(e => e.MemberProfileSignature).HasColumnType("BLOB");`.
     - In `SqliteChannelRepository.MapMemberToEntity`: populate the 4 properties when `member.IsActive && member.ProfileCredential is { } cred`, otherwise set all 4 to `null`.
     - In `SqliteChannelRepository.MapMemberToDomain`: reconstruct `GroupMemberProfileCredential` when `entity.MembershipStatus == 0 && entity.MemberProfileKey is { Length: 32 } && entity.MemberIdentityPublicKey is { Length: 32 } && entity.MemberProfileSignature is { Length: 64 }` (using `Math.Max(1u, entity.MemberProfileRevision ?? 1u)`).
  2. [`Percolator.Infrastructure/Persistence/Entities/IdentityProfileEntities.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Entities/IdentityProfileEntities.cs) & [`SqliteIdentityProfileRepository.cs:37-91`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/Persistence/Repositories/SqliteIdentityProfileRepository.cs#L37-L91):
     - Add `public uint ProfileRevision { get; set; } = 1;` to `IdentityProfileEntity`.
     - Pass `Math.Max(1u, entity.ProfileRevision)` to `IdentityProfile.Rehydrate(...)` in `GetByIdAsync` and `GetAllAsync`, and assign `ProfileRevision = profile.ProfileRevision` in both insert and update branches of `SaveAsync`.
  3. Create `Percolator.Infrastructure/Transport/Workers/GroupRosterProfileSyncHost.cs` and register `services.AddHostedService<GroupRosterProfileSyncHost>();` in [`InfrastructureServiceCollectionExtensions.AddChatInfrastructure`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs#L394-L421):
     - Implements `IHostedService`; constructor `(IServiceScopeFactory scopeFactory, IEventSubscriber eventSubscriber)`.
     - In `StartAsync`: `_subscription = _eventSubscriber.Subscribe<GroupRosterSynchronizedApplicationEvent>(OnEventAsync);`. In `StopAsync`: `_subscription?.Dispose();`.
     - In `OnEventAsync`: `using var scope = _scopeFactory.CreateScope(); var sync = scope.ServiceProvider.GetService<Percolator.Apps.Chat.Features.Profiles.IGroupRosterProfileSyncService>(); if (sync is not null) await sync.SyncGroupMemberProfilesAsync(ev.ChannelId, ev.LocalOwnerId, ct);`.
  4. **Tests**:
     - [`Persistence/Contacts/SqliteChannelRepositoryTests.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Infrastructure.Tests/Persistence/Contacts/SqliteChannelRepositoryTests.cs): add round-trip assertion for `ChannelMember.ProfileCredential` on `SaveGroupAsync` → `GetGroupByIdAsync`.
     - Create `Percolator.Infrastructure.Tests/Persistence/Vault/SqliteIdentityProfileRepositoryTests.cs` testing `IdentityProfile.IncrementProfileRevision()` round-trip across `SaveAsync` → `GetByIdAsync`.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore` exits `0`.

---

### Ticket `FEAT-GATE-01` — Simulator Surface Alignment & Full-Solution Gate

- **Dependencies**: `FEAT-INFRA-02`.
- **Allowed Projects to Modify**: `Percolator.Simulator`, `Percolator.Simulator.Tests`, `Percolator.Desktop`, `Percolator.Desktop.Tests`, `Percolator.Infrastructure.Windows.Tests`, `Percolator.ApplicationIntegrationTests` *(compile alignment only)*.
- **Changes**:
  1. [`Percolator.Simulator/Features/Nodes/IPersonaNodeFacade.cs`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Simulator/Features/Nodes/IPersonaNodeFacade.cs) & [`PersonaNodeFacade.cs:827-858`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs#L827-L858):
     - Add to `IPersonaNodeFacade` and implement on `PersonaNodeFacade` (following `RenameGroupAsync`'s scope + `_events.OnNext(new PersonaChannelUpdatedEvent(...))` pattern):
       - `Task<DomainResult> ChangeGroupMemberRoleAsync(ChannelId channelId, PublicIdentityId targetMemberId, ChannelRole newRole, CancellationToken ct = default);`
       - `Task<DomainResult<InvitationId>> InviteGroupMemberAsync(ChannelId channelId, PublicIdentityId inviteeId, ChannelRole role = ChannelRole.Member, CancellationToken ct = default);`
       - `Task<DomainResult> UpdateOwnGroupProfileAsync(ChannelId channelId, CancellationToken ct = default);`
  2. [`Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs:361-385`](file:///c:/Users/squir/source/repos/percolator/source/Percolator.Simulator/Features/Topology/SimulatedPersonaHost.cs#L361-L385):
     - Inside `PublishProfileAsync` (using its existing DI `scope`): load `identityProfile = await scope.ServiceProvider.GetRequiredService<IIdentityProfileRepository>().GetByIdAsync(PublicIdentityId, ct)`; if non-null and `identityProfile.ProfileRevision < ProfileRevision`, advance via `while (identityProfile.ProfileRevision < ProfileRevision) identityProfile.IncrementProfileRevision();` and save via `SaveAsync(identityProfile, ct)`.
  3. Run full-solution verification:
     - `dotnet test source/Percolator.sln --no-restore --verbosity minimal`
     - `source/.gemini/skills/qms-implementation-review-cycle/scripts/validate-qms-compliance.ps1`
- **Acceptance Criteria**:
  - [ ] All 13 test projects pass (`0` warnings/errors, `0` failed, `0` skipped) and QMS compliance passes, ready to execute [`plan-refactor.md`](file:///c:/Users/squir/source/repos/percolator/source/plan-refactor.md).
