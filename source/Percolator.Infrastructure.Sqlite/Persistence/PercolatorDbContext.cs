namespace Percolator.Infrastructure.Persistence;
using System;
using System.Linq;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Percolator.Infrastructure.Persistence.Entities;
public class PercolatorDbContext : DbContext
{
    public PercolatorDbContext(DbContextOptions<PercolatorDbContext> options)
        : base(options)
    {
    }
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToTicksConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<NullableDateTimeOffsetToTicksConverter>();
    }
    public DbSet<IdentityProfileEntity> IdentityProfiles => Set<IdentityProfileEntity>();
    public DbSet<LocalDeviceEntity> LocalDevices => Set<LocalDeviceEntity>();
    public DbSet<VaultIdentityKeyEntity> VaultIdentityKeys => Set<VaultIdentityKeyEntity>();
    public DbSet<VaultSignedPreKeyEntity> VaultSignedPreKeys => Set<VaultSignedPreKeyEntity>();
    public DbSet<VaultOneTimePreKeyEntity> VaultOneTimePreKeys => Set<VaultOneTimePreKeyEntity>();
    public DbSet<VaultPqSignedPreKeyEntity> VaultPqSignedPreKeys => Set<VaultPqSignedPreKeyEntity>();
    public DbSet<VaultPqOneTimePreKeyEntity> VaultPqOneTimePreKeys => Set<VaultPqOneTimePreKeyEntity>();
    public DbSet<VaultUsedPreKeyBaseKeyEntity> VaultUsedPreKeyBaseKeys => Set<VaultUsedPreKeyBaseKeyEntity>();
    public DbSet<VaultRatchetSessionEntity> VaultRatchetSessions => Set<VaultRatchetSessionEntity>();
    public DbSet<VaultSenderKeyRecordEntity> VaultSenderKeyRecords => Set<VaultSenderKeyRecordEntity>();
    public DbSet<VaultGroupCredentialsEntity> VaultGroupCredentials => Set<VaultGroupCredentialsEntity>();
    public DbSet<VaultAuthCredentialEntity> VaultAuthCredentials => Set<VaultAuthCredentialEntity>();
    public DbSet<VaultPendingHandshakeEntity> VaultPendingHandshakes => Set<VaultPendingHandshakeEntity>();
    public DbSet<OpsOutboxJobEntity> OpsOutboxJobs => Set<OpsOutboxJobEntity>();
    public DbSet<OpsPendingIngressEnvelopeEntity> OpsPendingIngressEnvelopes => Set<OpsPendingIngressEnvelopeEntity>();
    public DbSet<PeerContactEntity> PeerContacts => Set<PeerContactEntity>();
    public DbSet<PeerIdentityKeyPinEntity> PeerIdentityKeyPins => Set<PeerIdentityKeyPinEntity>();
    public DbSet<PeerContactDeviceEntity> PeerContactDevices => Set<PeerContactDeviceEntity>();
    public DbSet<ChatChannelEntity> ChatChannels => Set<ChatChannelEntity>();
    public DbSet<ChatChannelMemberEntity> ChatChannelMembers => Set<ChatChannelMemberEntity>();
    public DbSet<ChatChannelPayloadEntity> ChatChannelPayloads => Set<ChatChannelPayloadEntity>();
    public DbSet<RelayPreKeyEntity> RelayPreKeys => Set<RelayPreKeyEntity>();
    public DbSet<RelayOneTimePreKeyEntity> RelayOneTimePreKeys => Set<RelayOneTimePreKeyEntity>();
    public DbSet<RelayPqOneTimePreKeyEntity> RelayPqOneTimePreKeys => Set<RelayPqOneTimePreKeyEntity>();
    public DbSet<PendingMailboxRegistrationEntity> PendingMailboxRegistrations => Set<PendingMailboxRegistrationEntity>();
    public DbSet<LocalRelayAssociationEntity> LocalRelayAssociations => Set<LocalRelayAssociationEntity>();
    public DbSet<RelayProfileSlotEntity> RelayProfileSlots => Set<RelayProfileSlotEntity>();
    public DbSet<RelayLedgerEpochEntity> RelayLedgerEpochs => Set<RelayLedgerEpochEntity>();
    public DbSet<RelayLedgerActiveMemberEntity> RelayLedgerActiveMembers => Set<RelayLedgerActiveMemberEntity>();
    public DbSet<RelayLedgerPendingMemberEntity> RelayLedgerPendingMembers => Set<RelayLedgerPendingMemberEntity>();
    public DbSet<RelayServerSecretParamsEntity> RelayServerSecretParams => Set<RelayServerSecretParamsEntity>();
    public DbSet<RelayAciIdentityKeyPinEntity> RelayAciIdentityKeyPins => Set<RelayAciIdentityKeyPinEntity>();
    public DbSet<VaultSenderKeyDistributionEntity> VaultSenderKeyDistributions => Set<VaultSenderKeyDistributionEntity>();
    public DbSet<PeerProfileEntity> PeerProfiles => Set<PeerProfileEntity>();
    public DbSet<PeerProfileSnapshotEntity> PeerProfileSnapshots => Set<PeerProfileSnapshotEntity>();
    public DbSet<PeerMailboxRoutingEntity> PeerMailboxRouting => Set<PeerMailboxRoutingEntity>();
    public DbSet<PeerDeviceRegistrationEntity> PeerDeviceRegistrations => Set<PeerDeviceRegistrationEntity>();
    // Chunk 4.1 Chat Messaging Entities
    public DbSet<ChatMessageEntity> ChatMessages => Set<ChatMessageEntity>();
    public DbSet<ChatReactionEntity> ChatReactions => Set<ChatReactionEntity>();
    public DbSet<ChatMessageMentionEntity> ChatMessageMentions => Set<ChatMessageMentionEntity>();
    public DbSet<ChatAttachmentEntity> ChatAttachments => Set<ChatAttachmentEntity>();
    public DbSet<ChatGroupInvitationEntity> ChatGroupInvitations => Set<ChatGroupInvitationEntity>();
    public DbSet<ChatGroupInvitationMemberEntity> ChatGroupInvitationMembers => Set<ChatGroupInvitationMemberEntity>();
    public DbSet<ChatUnknownGroupMessageEntity> ChatUnknownGroupMessages => Set<ChatUnknownGroupMessageEntity>();
    public DbSet<PeerIntroductionConsentEntity> PeerIntroductionConsents => Set<PeerIntroductionConsentEntity>();
    public DbSet<RelayRegistrationEntity> RelayRegistrations => Set<RelayRegistrationEntity>();

    public DbSet<RelayMailboxBindingEntity> RelayMailboxBindings => Set<RelayMailboxBindingEntity>();
    public DbSet<RelayMailboxCapabilityEntity> RelayMailboxCapabilities => Set<RelayMailboxCapabilityEntity>();
    public DbSet<RelayMailboxAuthorizedTokenEntity> RelayMailboxAuthorizedTokens => Set<RelayMailboxAuthorizedTokenEntity>();
    public DbSet<RelayQueuedEnvelopeEntity> RelayQueuedEnvelopes => Set<RelayQueuedEnvelopeEntity>();
    // Chunk 4.4 File Transfer Entities
    public DbSet<TransferSessionEntity> TransferSessions => Set<TransferSessionEntity>();
    public DbSet<ManifestFileEntity> ManifestFiles => Set<ManifestFileEntity>();
    public DbSet<TransferBitfieldEntity> TransferBitfields => Set<TransferBitfieldEntity>();
    public DbSet<FilterPolicyEntity> FilterPolicies => Set<FilterPolicyEntity>();
    public DbSet<TransferSessionCertificateEntity> TransferSessionCertificates => Set<TransferSessionCertificateEntity>();
    public DbSet<TransferSessionRecipientEntity> TransferSessionRecipients => Set<TransferSessionRecipientEntity>();
    public DbSet<TransferSessionSelectedFileEntity> TransferSessionSelectedFiles => Set<TransferSessionSelectedFileEntity>();
    public DbSet<TransferSessionTransportContextEntity> TransferSessionTransportContexts => Set<TransferSessionTransportContextEntity>();
    public DbSet<TransferSessionDirectCandidateEntity> TransferSessionDirectCandidates => Set<TransferSessionDirectCandidateEntity>();
    public DbSet<FilterPolicyBlockedPeerEntity> FilterPolicyBlockedPeers => Set<FilterPolicyBlockedPeerEntity>();
    public DbSet<FilterPolicyBlockedRelayEntity> FilterPolicyBlockedRelays => Set<FilterPolicyBlockedRelayEntity>();
    public DbSet<IdentitySettingsEntity> IdentitySettings => Set<IdentitySettingsEntity>();
    public DbSet<AppSettingEntity> AppSettings => Set<AppSettingEntity>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        var byteArrayComparer = new ValueComparer<byte[]>(
            (c1, c2) => c1 == null ? c2 == null : c2 != null && c1.SequenceEqual(c2),
            c => c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
            c => c == null ? Array.Empty<byte>() : c.ToArray());
        // 1. Identity Profiles
        modelBuilder.Entity<PeerDeviceRegistrationEntity>(entity =>
        {
            entity.ToTable("peer_device_registrations");
            entity.HasKey(e => new { e.OwnerIdentityId, e.PeerIdentityId, e.RelayIdentityId, e.DeviceId });
        });

        modelBuilder.Entity<IdentityProfileEntity>(entity =>
        {
            entity.ToTable("identity_profiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.DisplayName).HasMaxLength(64).IsRequired();
            entity.Property(e => e.StatusBio).HasMaxLength(512);
            entity.Property(e => e.AvatarPng).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 2. Local Devices
        modelBuilder.Entity<LocalDeviceEntity>(entity =>
        {
            entity.ToTable("local_devices");
            entity.HasKey(e => new { e.OwnerIdentityId, e.DeviceId });
            entity.Property(e => e.DevicePublicKey).HasColumnType("BLOB");
            entity.Property(e => e.LinkProofSignature).HasColumnType("BLOB");
            entity.HasOne<IdentityProfileEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerIdentityId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 3. Vault Identity Keys
        modelBuilder.Entity<VaultIdentityKeyEntity>(entity =>
        {
            entity.ToTable("vault_identity_keys");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.PublicKey).HasColumnType("BLOB");
            entity.Property(e => e.PrivateKey).HasColumnType("BLOB");
            entity.Property(e => e.ProfileKey).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });
        // 4. Vault Signed Prekeys
        modelBuilder.Entity<VaultSignedPreKeyEntity>(entity =>
        {
            entity.ToTable("vault_signed_prekeys");
            entity.HasKey(e => new { e.OwnerIdentityId, e.DeviceId, e.KeyId });
            entity.HasIndex(e => new { e.OwnerIdentityId, e.DeviceId, e.IsCurrent });
            entity.Property(e => e.PublicKey).HasColumnType("BLOB");
            entity.Property(e => e.Signature).HasColumnType("BLOB");
            entity.Property(e => e.PrivateKey).HasColumnType("BLOB");
            entity.HasOne<VaultIdentityKeyEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerIdentityId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 5. Vault OneTime Prekeys
        modelBuilder.Entity<VaultOneTimePreKeyEntity>(entity =>
        {
            entity.ToTable("vault_onetime_prekeys");
            entity.HasKey(e => new { e.OwnerIdentityId, e.DeviceId, e.KeyId });
            entity.Property(e => e.PublicKey).HasColumnType("BLOB");
            entity.Property(e => e.PrivateKey).HasColumnType("BLOB");
            entity.HasIndex(e => new { e.OwnerIdentityId, e.DeviceId, e.IsConsumed })
                .HasDatabaseName("ix_vault_opk_unconsumed");
            entity.HasOne<VaultIdentityKeyEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerIdentityId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 5a. Vault PQ Signed Prekeys (ML-KEM-1024 last-resort generations)
        modelBuilder.Entity<VaultPqSignedPreKeyEntity>(entity =>
        {
            entity.ToTable("vault_pq_signed_prekeys");
            entity.HasKey(e => new { e.OwnerIdentityId, e.DeviceId, e.KeyId });
            entity.HasIndex(e => new { e.OwnerIdentityId, e.DeviceId, e.IsCurrent });
            entity.Property(e => e.PublicKey).HasColumnType("BLOB");
            entity.Property(e => e.Signature).HasColumnType("BLOB");
            entity.Property(e => e.PrivateKey).HasColumnType("BLOB");
            entity.HasOne<VaultIdentityKeyEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerIdentityId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 5b. Vault PQ OneTime Prekeys
        modelBuilder.Entity<VaultPqOneTimePreKeyEntity>(entity =>
        {
            entity.ToTable("vault_pq_onetime_prekeys");
            entity.HasKey(e => new { e.OwnerIdentityId, e.DeviceId, e.KeyId });
            entity.Property(e => e.PublicKey).HasColumnType("BLOB");
            entity.Property(e => e.Signature).HasColumnType("BLOB");
            entity.Property(e => e.PrivateKey).HasColumnType("BLOB");
            entity.HasIndex(e => new { e.OwnerIdentityId, e.DeviceId, e.IsConsumed })
                .HasDatabaseName("ix_vault_pqopk_unconsumed");
            entity.HasOne<VaultIdentityKeyEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerIdentityId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 5c. Vault Used PreKey Base Keys (durable responder replay gate)
        modelBuilder.Entity<VaultUsedPreKeyBaseKeyEntity>(entity =>
        {
            entity.ToTable("vault_used_prekey_base_keys");
            entity.HasKey(e => new { e.OwnerIdentityId, e.DeviceId, e.PqPreKeyId, e.SignedPreKeyId, e.BaseKey });
            entity.Property(e => e.BaseKey).HasColumnType("BLOB");
            entity.HasOne<VaultIdentityKeyEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerIdentityId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 6. Vault Ratchet Sessions (single atomic RecordStructure per 5-tuple)
        modelBuilder.Entity<VaultRatchetSessionEntity>(entity =>
        {
            entity.ToTable("vault_ratchet_sessions");
            entity.HasKey(e => new { e.OwnerIdentityId, e.OwnerDeviceId, e.RemotePeerId, e.RemoteDeviceId, e.RelayIdentityId });
            entity.Property(e => e.RecordBytes).HasColumnType("BLOB");
        });
        // 7. Vault Sender Key Records (opaque native libsignal SenderKeyRecord blobs)
        modelBuilder.Entity<VaultSenderKeyRecordEntity>(entity =>
        {
            entity.ToTable("vault_sender_key_records");
            entity.HasKey(e => new { e.ChannelId, e.SenderIdentityId, e.SenderDeviceId });
            entity.Property(e => e.RecordBytes).HasColumnType("BLOB");
        });
        // 8. Vault Group Credentials
        modelBuilder.Entity<VaultGroupCredentialsEntity>(entity =>
        {
            entity.ToTable("vault_group_credentials");
            entity.HasKey(e => e.ChannelId);
            entity.Property(e => e.MasterKey).HasColumnType("BLOB");
            entity.Property(e => e.LocalBlobKey).HasColumnType("BLOB");
            entity.Property(e => e.CurrentEpoch).HasDefaultValue(0u);
        });
        // 9. Vault Auth Credentials (client-side zkgroup credential cache)
        modelBuilder.Entity<VaultAuthCredentialEntity>(entity =>
        {
            entity.ToTable("vault_auth_credentials");
            entity.HasKey(e => new { e.RelayIdentityId, e.OwnerIdentityId, e.RedemptionTimeEpochSeconds });
            entity.Property(e => e.ServerPublicParams).HasColumnType("BLOB");
            entity.Property(e => e.Credential).HasColumnType("BLOB");
        });
        // 10. Vault Pending Handshakes
        modelBuilder.Entity<VaultPendingHandshakeEntity>(entity =>
        {
            entity.ToTable("vault_pending_handshakes");
            entity.HasKey(e => new { e.RecipientIdentityId, e.RelayIdentityId, e.SenderIdentityId, e.SenderDeviceId });
            entity.Property(e => e.EnvelopePayload).HasColumnType("BLOB");
        });
        // 11. Ops Outbox Jobs
        modelBuilder.Entity<OpsOutboxJobEntity>(entity =>
        {
            entity.ToTable("ops_outbox_jobs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Payload).HasColumnType("BLOB");
            entity.Property(e => e.CachedDeviceEnvelopesBlob).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.TargetRelayEndpoint).IsRequired().HasMaxLength(2048);
            entity.Property(e => e.TargetRoutingToken).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.TargetDeliveryToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.HasIndex(e => new { e.Status, e.NextAttemptAtUtc, e.SequenceNumber })
                .HasDatabaseName("ix_ops_outbox_due");
            entity.HasIndex(e => new { e.OwnerIdentityId, e.Status, e.SequenceNumber })
                .HasDatabaseName("ix_ops_outbox_owner");
            entity.HasIndex(e => new { e.Status, e.CreatedAtUtc })
                .HasDatabaseName("ix_ops_outbox_retention");
        });
        // 12. Ops Pending Ingress — persist-then-ack mailbox drain spool
        modelBuilder.Entity<OpsPendingIngressEnvelopeEntity>(entity =>
        {
            entity.ToTable("ops_pending_ingress");
            entity.HasKey(e => e.SequenceNumber);
            entity.Property(e => e.QueueId).HasMaxLength(128).IsRequired();
            entity.Property(e => e.RoutingToken).HasColumnType("BLOB");
            entity.Property(e => e.Ciphertext).HasColumnType("BLOB");
            entity.HasIndex(e => new { e.OwnerIdentityId, e.RelayIdentityId, e.QueueId })
                .IsUnique()
                .HasDatabaseName("ix_ops_pending_ingress_dedup");
            entity.HasIndex(e => new { e.OwnerIdentityId, e.RelayIdentityId, e.RecipientDeviceId, e.SequenceNumber })
                .HasDatabaseName("ix_ops_pending_ingress_owner_order");
        });
        // 13. Peer Contacts
        modelBuilder.Entity<PeerContactEntity>(entity =>
        {
            entity.ToTable("peer_contacts");
            entity.HasKey(e => new { e.OwnerIdentityId, e.RemotePeerId });
            entity.Property(e => e.Nickname).HasMaxLength(64).IsRequired();
            entity.Property(e => e.PrimaryPublicKey).HasColumnType("BLOB");
            entity.HasIndex(e => new { e.OwnerIdentityId, e.Nickname })
                .HasDatabaseName("ix_peer_contact_nickname");
        });
        modelBuilder.Entity<PeerIdentityKeyPinEntity>(entity =>
        {
            entity.ToTable("peer_identity_key_pins");
            entity.HasKey(e => new { e.OwnerIdentityId, e.PeerIdentityId });
            entity.Property(e => e.IdentityPublicKey).HasColumnType("BLOB").IsRequired();
        });
        // 15. Peer Contact Devices
        modelBuilder.Entity<PeerContactDeviceEntity>(entity =>
        {
            entity.ToTable("peer_contact_devices");
            entity.HasKey(e => new { e.OwnerIdentityId, e.RemotePeerId, e.DeviceId });
            entity.HasOne<PeerContactEntity>()
                .WithMany()
                .HasForeignKey(e => new { e.OwnerIdentityId, e.RemotePeerId })
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 16. Chat Channels
        modelBuilder.Entity<ChatChannelEntity>(entity =>
        {
            entity.ToTable("chat_channels");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).HasMaxLength(128).IsRequired();
            entity.Property(e => e.RelayEndpoint).HasMaxLength(256);
            entity.Property(e => e.GroupDescription).HasMaxLength(480);
            entity.Property(e => e.GroupAvatarSerializedReference).HasColumnType("BLOB");
            entity.Property(e => e.GroupAvatarMimeType).HasMaxLength(64);
            entity.HasIndex(e => e.LastActivityUtc)
                .HasDatabaseName("ix_chat_channel_activity");
            entity.HasIndex(e => new { e.Type, e.OwnerIdentityId, e.RemotePeerId })
                .HasDatabaseName("ix_chat_channel_direct");
        });
        // 17. Chat Channel Members
        modelBuilder.Entity<ChatChannelMemberEntity>(entity =>
        {
            entity.ToTable("chat_channel_members");
            entity.HasKey(e => new { e.ChannelId, e.MemberIdentityId });
            entity.Property(e => e.MemberProfileKey).HasColumnType("BLOB");
            entity.Property(e => e.MemberIdentityPublicKey).HasColumnType("BLOB");
            entity.Property(e => e.MemberProfileSignature).HasColumnType("BLOB");
            entity.HasOne<ChatChannelEntity>()
                .WithMany()
                .HasForeignKey(e => e.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.MemberIdentityId)
                .HasDatabaseName("ix_chat_member_identity");
        });
        // 18. Chat Channel Payloads
        modelBuilder.Entity<ChatChannelPayloadEntity>(entity =>
        {
            entity.ToTable("chat_channel_payloads");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EncryptedPayload).HasColumnType("BLOB");
            entity.HasOne<ChatChannelEntity>()
                .WithMany()
                .HasForeignKey(e => e.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.ChannelId, e.SentAtUtc })
                .HasDatabaseName("ix_chat_payload_chronological");
        });
        // 19. Relay Prekeys
        modelBuilder.Entity<RelayPreKeyEntity>(entity =>
        {
            entity.ToTable("relay_prekeys");
            entity.HasKey(e => new { e.RoutingToken, e.DeviceId });
            entity.Property(e => e.RoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.IdentityKey).HasColumnType("BLOB");
            entity.Property(e => e.SignedPreKey).HasColumnType("BLOB");
            entity.Property(e => e.SignedPreKeySignature).HasColumnType("BLOB");
            entity.Property(e => e.PqLastResortPublicKey).HasColumnType("BLOB");
            entity.Property(e => e.PqLastResortSignature).HasColumnType("BLOB");
            entity.HasIndex(e => e.UpdatedAtUtc)
                .HasDatabaseName("ix_relay_prekeys_updated");
        });
        modelBuilder.Entity<RelayOneTimePreKeyEntity>(entity =>
        {
            entity.ToTable("relay_onetime_prekeys");
            entity.HasKey(e => new { e.OwnerRoutingToken, e.DeviceId, e.PreKeyId });
            entity.Property(e => e.OwnerRoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.PublicKey).HasColumnType("BLOB").IsRequired();
        });
        modelBuilder.Entity<RelayPqOneTimePreKeyEntity>(entity =>
        {
            entity.ToTable("relay_pq_onetime_prekeys");
            entity.HasKey(e => new { e.OwnerRoutingToken, e.DeviceId, e.PreKeyId });
            entity.Property(e => e.OwnerRoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.PublicKey).HasColumnType("BLOB").IsRequired();
            entity.Property(e => e.Signature).HasColumnType("BLOB").IsRequired();
        });
        modelBuilder.Entity<PendingMailboxRegistrationEntity>(entity =>
        {
            entity.ToTable("pending_mailbox_registrations");
            entity.HasKey(e => new { e.RelayId, e.ApplicantRoutingToken });
            entity.Property(e => e.ApplicantRoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.ApplicantIdentityKey).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });
        modelBuilder.Entity<LocalRelayAssociationEntity>(entity =>
        {
            entity.ToTable("local_relay_associations");
            entity.HasKey(e => new { e.RelayId, e.AuthorizedRoutingToken });
            entity.Property(e => e.AuthorizedRoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 20. Relay Profile Slots
        modelBuilder.Entity<RelayProfileSlotEntity>(entity =>
        {
            entity.ToTable("relay_profile_slots");
            entity.HasKey(e => e.BlindedLocator);
            entity.Property(e => e.BlindedLocator).HasColumnType("BLOB");
            entity.Property(e => e.WriteTokenHash).HasColumnType("BLOB");
            entity.Property(e => e.Ciphertext).HasColumnType("BLOB");
            entity.Property(e => e.Nonce).HasColumnType("BLOB");
            entity.HasIndex(e => e.ExpiresAtUtc)
                .HasDatabaseName("ix_relay_profile_expiry");
        });
        // 21. Relay Ledger Epochs
        modelBuilder.Entity<RelayLedgerEpochEntity>(entity =>
        {
            entity.ToTable("relay_ledger_epochs");
            entity.HasKey(e => e.ChannelId);
            entity.Property(e => e.EncryptedTitle).HasColumnType("BLOB");
            entity.Property(e => e.EncryptedDisappearingTimer).HasColumnType("BLOB");
            entity.Property(e => e.EncryptedAvatar).HasColumnType("BLOB");
            entity.Property(e => e.EncryptedDescription).HasColumnType("BLOB");
            entity.Property(e => e.ZkPublicParams).HasColumnType("BLOB");
            entity.HasIndex(e => e.RelayIdentityId)
                .HasDatabaseName("ix_relay_ledger_relay");
        });
        // 21a. Relay Ledger Active & Pending Members
        modelBuilder.Entity<RelayLedgerActiveMemberEntity>(entity =>
        {
            entity.ToTable("relay_ledger_active_members");
            entity.HasKey(e => new { e.ChannelId, e.UuidCiphertext });
            entity.Property(e => e.UuidCiphertext).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.EncryptedProfileCredential).HasColumnType("BLOB");
            entity.HasOne<RelayLedgerEpochEntity>()
                .WithMany()
                .HasForeignKey(e => e.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<RelayLedgerPendingMemberEntity>(entity =>
        {
            entity.ToTable("relay_ledger_pending_members");
            entity.HasKey(e => new { e.ChannelId, e.UuidCiphertext });
            entity.Property(e => e.UuidCiphertext).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.AddedByCiphertext).HasColumnType("BLOB");
            entity.HasOne<RelayLedgerEpochEntity>()
                .WithMany()
                .HasForeignKey(e => e.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 21b. Relay Server Secret Params (zkgroup issuance/verification root)
        modelBuilder.Entity<RelayServerSecretParamsEntity>(entity =>
        {
            entity.ToTable("relay_server_secret_params");
            entity.HasKey(e => e.RelayIdentityId);
            entity.Property(e => e.SecretParams).HasColumnType("BLOB");
        });
        // 21c. Relay ACI Identity Key Pins (blind TOFU pins, zero mailbox linkage)
        modelBuilder.Entity<RelayAciIdentityKeyPinEntity>(entity =>
        {
            entity.ToTable("relay_aci_identity_key_pins");
            entity.HasKey(e => e.Aci);
            entity.Property(e => e.Aci).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.IdentityKey).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });
        // 22. Vault Sender Key Distributions (SenderKeySharedWith — session-flow §9.2)
        modelBuilder.Entity<VaultSenderKeyDistributionEntity>(entity =>
        {
            entity.ToTable("vault_sender_key_distributions");
            entity.HasKey(e => new { e.ChannelId, e.RecipientIdentityId, e.RecipientDeviceId });
            entity.HasIndex(e => new { e.ChannelId, e.ChainId })
                .HasDatabaseName("ix_vault_sender_key_dist_channel_chain");
        });
        // 23. Peer Profiles
        modelBuilder.Entity<PeerProfileEntity>(entity =>
        {
            entity.ToTable("peer_profiles");
            entity.HasKey(e => new { e.OwnerIdentityId, e.PeerId });
            entity.Property(e => e.DisplayName).HasMaxLength(64).IsRequired();
            entity.Property(e => e.StatusBio).HasMaxLength(512);
            entity.Property(e => e.AvatarReferenceBlob).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 24. Peer Profile Snapshots
        modelBuilder.Entity<PeerProfileSnapshotEntity>(entity =>
        {
            entity.ToTable("peer_profile_snapshots");
            entity.HasKey(e => new { e.OwnerIdentityId, e.PeerId, e.SourceEndpoint });
            entity.Property(e => e.BlindedLocator).HasColumnType("BLOB");
            entity.Property(e => e.MetadataBlob).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.HasIndex(e => new { e.OwnerIdentityId, e.PeerId, e.LastObservedAtUtc })
                .HasDatabaseName("ix_peer_snapshot_recency");
        });
        // 25. Peer Mailbox Routing
        modelBuilder.Entity<PeerMailboxRoutingEntity>(entity =>
        {
            entity.ToTable("peer_mailbox_routing");
            entity.HasKey(e => new { e.OwnerIdentityId, e.PeerId, e.RelayIdentityId });
            entity.Property(e => e.DeliveryToken).HasColumnType("BLOB");
            entity.HasIndex(e => new { e.OwnerIdentityId, e.PeerId, e.LastObservedAtUtc })
                .HasDatabaseName("ix_peer_mailbox_observed");
        });
        // 26. Chat Messages
        modelBuilder.Entity<ChatMessageEntity>(entity =>
        {
            entity.ToTable("chat_messages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.AuthorId).HasColumnType("BLOB");
            entity.Property(e => e.ReplyAuthorId).HasColumnType("BLOB");
            entity.Property(e => e.DeletedBy).HasColumnType("BLOB");
            entity.Property(e => e.LinkPreviewThumbnailSha256).HasColumnType("BLOB");
            entity.Property(e => e.LinkPreviewThumbnailKey).HasColumnType("BLOB");
            entity.Property(e => e.LinkPreviewThumbnailNonce).HasColumnType("BLOB");
            entity.Property(e => e.TimestampUnixMs).HasConversion<long>();
            entity.Property(e => e.ExpiresAtUnixMs).HasConversion<long?>();
            entity.Property(e => e.DeliveredAtUnixMs).HasConversion<long?>();
            entity.Property(e => e.ReadAtUnixMs).HasConversion<long?>();
            entity.Property(e => e.EditedAtUnixMs).HasConversion<long?>();
            entity.Property(e => e.DeletedAtUnixMs).HasConversion<long?>();
            entity.Property(e => e.ReceivedAtUnixMs).HasConversion<long?>();
            entity.HasIndex(e => new { e.ChannelId, e.TimestampUnixMs })
                .HasDatabaseName("ix_chat_timeline");
            entity.HasIndex(e => new { e.ChannelId, e.ReceivedAtUnixMs, e.Id })
                .HasDatabaseName("ix_chat_timeline_received");
            entity.HasIndex(e => e.ExpiresAtUnixMs)
                .HasDatabaseName("ix_chat_expiry");
        });
        // 27. Chat Message Mentions
        modelBuilder.Entity<ChatMessageMentionEntity>(entity =>
        {
            entity.ToTable("chat_message_mentions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.IdentityId).HasColumnType("BLOB");
            entity.HasIndex(e => e.IdentityId).HasDatabaseName("ix_chat_mention_identity");
            entity.HasOne<ChatMessageEntity>()
                .WithMany()
                .HasForeignKey(e => e.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 28. Chat Reactions
        modelBuilder.Entity<ChatReactionEntity>(entity =>
        {
            entity.ToTable("chat_reactions");
            entity.HasKey(e => new { e.MessageId, e.ReactorId, e.Emoji });
            entity.Property(e => e.ReactorId).HasColumnType("BLOB");
            entity.Property(e => e.Emoji).HasMaxLength(32).IsRequired();
            entity.HasOne<ChatMessageEntity>()
                .WithMany()
                .HasForeignKey(e => e.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 29. Chat Attachments
        modelBuilder.Entity<ChatAttachmentEntity>(entity =>
        {
            entity.ToTable("chat_attachments");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.BlobSha256).HasColumnType("BLOB");
            entity.Property(e => e.BaseNonce).HasColumnType("BLOB");
            entity.Property(e => e.EncryptionKey).HasColumnType("BLOB");
            entity.Property(e => e.Waveform).HasColumnType("BLOB");
            entity.Property(e => e.InlineBytes).HasColumnType("BLOB");
            entity.HasOne<ChatMessageEntity>()
                .WithMany()
                .HasForeignKey(e => e.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 30. Chat Group Invitations
        modelBuilder.Entity<ChatGroupInvitationEntity>(entity =>
        {
            entity.ToTable("chat_group_invitations");
            entity.HasKey(e => new { e.RecipientIdentityId, e.Id });
            entity.Property(e => e.InviterId).HasColumnType("BLOB");
            entity.Property(e => e.GroupName).IsRequired();
            entity.Property(e => e.ExpiresAtUnixMs).HasConversion<long>();
            entity.Property(e => e.RespondedAtUnixMs).HasConversion<long?>();
            entity.Property(e => e.GroupMasterKey).HasColumnType("BLOB");
            entity.Property(e => e.GroupPublicParams).HasColumnType("BLOB");
            entity.Property(e => e.RelaySigningPublicKey).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });
        modelBuilder.Entity<ChatGroupInvitationMemberEntity>(entity =>
        {
            entity.ToTable("chat_group_invitation_members");
            entity.HasKey(e => new { e.RecipientIdentityId, e.InvitationId, e.Ordinal });
            entity.Property(e => e.MemberId).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.HasIndex(e => e.MemberId).HasDatabaseName("ix_group_invitation_member_identity");
            entity.HasOne<ChatGroupInvitationEntity>()
                .WithMany()
                .HasForeignKey(e => new { e.RecipientIdentityId, e.InvitationId })
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 31. Chat Unknown Group Messages
        modelBuilder.Entity<ChatUnknownGroupMessageEntity>(entity =>
        {
            entity.ToTable("chat_unknown_group_messages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.AuthorId).HasColumnType("BLOB");
            entity.Property(e => e.EncryptedPayload).HasColumnType("BLOB");
            entity.Property(e => e.ReceivedAtUnixMs).HasConversion<long>();
            entity.Property(e => e.ExpiresAtUnixMs).HasConversion<long>();
            entity.HasIndex(e => e.ExpiresAtUnixMs)
                .HasDatabaseName("ix_unknown_group_expiry");
            entity.HasIndex(e => e.ReceivedAtUnixMs)
                .HasDatabaseName("ix_unknown_group_received");
        });
        // 31.1 Peer Introduction Consents
        modelBuilder.Entity<PeerIntroductionConsentEntity>(entity =>
        {
            entity.ToTable("peer_introduction_consents");
            entity.HasKey(e => e.RequestId);
            entity.Property(e => e.LocalIdentityId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.RemotePeerId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.CandidatePeerId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.CandidateDisplayName).HasMaxLength(256).IsRequired();
            entity.Property(e => e.InvitationData).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.CreatedAtUnixMs).HasConversion<long>();
            entity.Property(e => e.RespondedAtUnixMs).HasConversion<long>();
            entity.HasIndex(e => new { e.LocalIdentityId, e.Status }).HasDatabaseName("ix_intro_consent_owner_status");
            entity.HasIndex(e => e.ChannelId).HasDatabaseName("ix_intro_consent_channel");
        });
        // 32. File Transfer Sessions (Chunk 4.4)

        modelBuilder.Entity<TransferSessionEntity>(entity =>
        {
            entity.ToTable("ft_transfer_sessions");
            entity.HasKey(e => e.TransferId);
            entity.Property(e => e.InitiatorId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.MerkleRoot).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.ConcatenatedLeaves).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 35. File Transfer Manifest Files (Chunk 4.4)
        modelBuilder.Entity<ManifestFileEntity>(entity =>
        {
            entity.ToTable("ft_manifest_files");
            entity.HasKey(e => new { e.TransferId, e.FileIndex });
            entity.HasOne<TransferSessionEntity>()
                .WithMany()
                .HasForeignKey(e => e.TransferId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 36. File Transfer Bitfields (Chunk 4.4)
        modelBuilder.Entity<TransferBitfieldEntity>(entity =>
        {
            entity.ToTable("ft_transfer_bitfields");
            entity.HasKey(e => e.TransferId);
            entity.Property(e => e.BitfieldBytes).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.HasOne<TransferSessionEntity>()
                .WithOne()
                .HasForeignKey<TransferBitfieldEntity>(e => e.TransferId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 37a. File Transfer Session Recipients
        modelBuilder.Entity<TransferSessionRecipientEntity>(entity =>
        {
            entity.ToTable("ft_session_recipients");
            entity.HasKey(e => new { e.TransferId, e.RecipientIdentityId });
            entity.Property(e => e.RecipientIdentityId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.HasOne<TransferSessionEntity>()
                .WithMany()
                .HasForeignKey(e => e.TransferId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 37b. File Transfer Session Selected Files
        modelBuilder.Entity<TransferSessionSelectedFileEntity>(entity =>
        {
            entity.ToTable("ft_session_selected_files");
            entity.HasKey(e => new { e.TransferId, e.FileIndex });
            entity.HasOne<TransferSessionEntity>()
                .WithMany()
                .HasForeignKey(e => e.TransferId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 37c. File Transfer Session Transport Contexts (Independent table, matching ft_session_certificates)
        modelBuilder.Entity<TransferSessionTransportContextEntity>(entity =>
        {
            entity.ToTable("ft_session_transport_contexts");
            entity.HasKey(e => e.TransferId);
            entity.Property(e => e.LocalIdentityId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.SwarmRendezvousId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.EphemeralPeerId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.StreamAuthToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.RelayPipeToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.SenderCertSha256).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 37d. File Transfer Session Direct Candidates
        modelBuilder.Entity<TransferSessionDirectCandidateEntity>(entity =>
        {
            entity.ToTable("ft_session_direct_candidates");
            entity.HasKey(e => new { e.TransferId, e.Host, e.Port });
            entity.HasOne<TransferSessionTransportContextEntity>()
                .WithMany()
                .HasForeignKey(e => e.TransferId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 38. File Transfer Filter Policies (Chunk 4.4)
        modelBuilder.Entity<FilterPolicyEntity>(entity =>
        {
            entity.ToTable("ft_filter_policies");
            entity.HasKey(e => e.OwnerId);
            entity.Property(e => e.OwnerId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 38a. File Transfer Filter Policy Blocked Peers
        modelBuilder.Entity<FilterPolicyBlockedPeerEntity>(entity =>
        {
            entity.ToTable("ft_filter_policy_blocked_peers");
            entity.HasKey(e => new { e.OwnerId, e.BlockedPeerId });
            entity.Property(e => e.OwnerId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.BlockedPeerId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.HasOne<FilterPolicyEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 38b. File Transfer Filter Policy Blocked Relays
        modelBuilder.Entity<FilterPolicyBlockedRelayEntity>(entity =>
        {
            entity.ToTable("ft_filter_policy_blocked_relays");
            entity.HasKey(e => new { e.OwnerId, e.RelayEndpointUri });
            entity.Property(e => e.OwnerId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.HasOne<FilterPolicyEntity>()
                .WithMany()
                .HasForeignKey(e => e.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 38c. File Transfer Ephemeral Session Certificates
        modelBuilder.Entity<TransferSessionCertificateEntity>(entity =>
        {
            entity.ToTable("ft_session_certificates");
            entity.HasKey(e => e.TransferId);
            entity.Property(e => e.CertSha256).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.CertificateDer).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.PrivateKeyPkcs8).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 39. Relay Registrations (Phase 3)
        modelBuilder.Entity<RelayRegistrationEntity>(entity =>
        {
            entity.ToTable("relay_registrations");
            entity.HasKey(e => e.RelayIdentityId);
            entity.Property(e => e.Endpoint).HasMaxLength(256).IsRequired();
            entity.Property(e => e.PinnedCertificateSha256).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.RelaySigningPublicKey).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });
        modelBuilder.Entity<RelayMailboxBindingEntity>(entity =>
        {
            entity.ToTable("relay_mailbox_bindings");
            entity.HasKey(e => new { e.RelayIdentityId, e.OwnerIdentityId, e.DeviceId });
            entity.HasIndex(e => e.OwnerIdentityId);
            entity.Property(e => e.RoutingToken).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DrainToken).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.PreviousDrainToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.Status).HasDefaultValue(1);
            entity.HasOne<RelayRegistrationEntity>()
                .WithMany()
                .HasForeignKey(e => e.RelayIdentityId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 40. Relay Mailbox Capabilities (Phase 3)
        modelBuilder.Entity<RelayMailboxCapabilityEntity>(entity =>
        {
            entity.ToTable("relay_mailbox_capabilities");
            entity.HasKey(e => e.RoutingToken);
            entity.HasIndex(e => new { e.OwnerIdentityId, e.DeviceId });
            entity.Property(e => e.RoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeliveryToken).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DrainToken).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.IdentityKey).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });
        modelBuilder.Entity<RelayMailboxAuthorizedTokenEntity>(entity =>
        {
            entity.ToTable("relay_mailbox_authorized_tokens");
            entity.HasKey(e => new { e.RoutingToken, e.Ordinal });
            entity.Property(e => e.RoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeliveryToken).HasColumnType("BLOB").IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.HasOne<RelayMailboxCapabilityEntity>()
                .WithMany()
                .HasForeignKey(e => e.RoutingToken)
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<RelayQueuedEnvelopeEntity>(entity =>
        {
            entity.ToTable("relay_queued_envelopes");
            entity.HasKey(e => e.QueueId);
            entity.HasIndex(e => new { e.OwnerIdentityId, e.DeviceId });
            entity.HasIndex(e => e.ExpiresAtUtc);
            entity.Property(e => e.RoutingToken).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.EnvelopePayload).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
            entity.HasIndex(e => new { e.RoutingToken, e.Ordinal }).IsUnique();
            entity.HasOne<RelayMailboxCapabilityEntity>()
                .WithMany()
                .HasForeignKey(e => e.RoutingToken)
                .OnDelete(DeleteBehavior.Cascade);
        });
        // 41. Identity Settings (vault-stored launch preferences, personas + relay hosts)
        modelBuilder.Entity<IdentitySettingsEntity>(entity =>
        {
            entity.ToTable("identity_settings");
            entity.HasKey(e => e.IdentityId);
            entity.Property(e => e.IdentityId).HasColumnType("BLOB").Metadata.SetValueComparer(byteArrayComparer);
        });
        // 42. App Settings (vault-global key/value)
        modelBuilder.Entity<AppSettingEntity>(entity =>
        {
            entity.ToTable("app_settings");
            entity.HasKey(e => e.SettingKey);
            entity.Property(e => e.SettingValue).IsRequired();
        });
        // Apply snake_case naming convention to all columns
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }
        }
    }
    private static string ToSnakeCase(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new StringBuilder(input.Length + 4);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (char.IsUpper(c))
            {
                if (i > 0)
                {
                    sb.Append('_');
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
public sealed class DateTimeOffsetToTicksConverter : ValueConverter<DateTimeOffset, long>
{
    public DateTimeOffsetToTicksConverter()
        : base(
            d => d.UtcTicks,
            ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
    {
    }
}
public sealed class NullableDateTimeOffsetToTicksConverter : ValueConverter<DateTimeOffset?, long?>
{
    public NullableDateTimeOffsetToTicksConverter()
        : base(
            d => d.HasValue ? d.Value.UtcTicks : null,
            ticks => ticks.HasValue ? new DateTimeOffset(ticks.Value, TimeSpan.Zero) : null)
    {
    }
}
