namespace Percolator.Infrastructure.Postgres.Persistence;

using System;
using System.Linq;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Percolator.Infrastructure.Postgres.Persistence.Entities;

/// <summary>
/// Relay-host persistence on PostgreSQL — the 16-table blind-relay schema. Table and
/// column names are verbatim 1:1 with the SQLite model (snake_case, public schema).
/// Provider deltas: byte[] maps natively to bytea, DateTimeOffset to timestamptz
/// (no ticks converters), Guid to uuid, and uint properties convert to bigint.
/// </summary>
public class PercolatorRelayDbContext : DbContext
{
    public PercolatorRelayDbContext(DbContextOptions<PercolatorRelayDbContext> options)
        : base(options)
    {
    }

    public DbSet<VaultIdentityKeyEntity> VaultIdentityKeys => Set<VaultIdentityKeyEntity>();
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
    public DbSet<RelayMailboxBindingEntity> RelayMailboxBindings => Set<RelayMailboxBindingEntity>();
    public DbSet<RelayMailboxCapabilityEntity> RelayMailboxCapabilities => Set<RelayMailboxCapabilityEntity>();
    public DbSet<RelayMailboxAuthorizedTokenEntity> RelayMailboxAuthorizedTokens => Set<RelayMailboxAuthorizedTokenEntity>();
    public DbSet<RelayQueuedEnvelopeEntity> RelayQueuedEnvelopes => Set<RelayQueuedEnvelopeEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        var byteArrayComparer = new ValueComparer<byte[]>(
            (c1, c2) => c1 == null ? c2 == null : c2 != null && c1.SequenceEqual(c2),
            c => c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
            c => c == null ? Array.Empty<byte>() : c.ToArray());

        // Vault Identity Keys (relay signing keys only — persona vault stays on SQLite)
        modelBuilder.Entity<VaultIdentityKeyEntity>(entity =>
        {
            entity.ToTable("vault_identity_keys");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ProfileKey).IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });

        // Relay Prekeys
        modelBuilder.Entity<RelayPreKeyEntity>(entity =>
        {
            entity.ToTable("relay_prekeys");
            entity.HasKey(e => new { e.RoutingToken, e.DeviceId });
            entity.Property(e => e.RoutingToken).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeviceId).HasConversion<long>();
            entity.Property(e => e.RegistrationId).HasConversion<long>();
            entity.Property(e => e.SignedPreKeyId).HasConversion<long>();
            entity.Property(e => e.PqLastResortKeyId).HasConversion<long>();
            entity.HasIndex(e => e.IdentityKey)
                .HasDatabaseName("ix_relay_prekeys_identity_key");
            entity.HasIndex(e => e.UpdatedAtUtc)
                .HasDatabaseName("ix_relay_prekeys_updated");
        });
        modelBuilder.Entity<RelayOneTimePreKeyEntity>(entity =>
        {
            entity.ToTable("relay_onetime_prekeys");
            entity.HasKey(e => new { e.OwnerRoutingToken, e.DeviceId, e.PreKeyId });
            entity.Property(e => e.OwnerRoutingToken).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeviceId).HasConversion<long>();
            entity.Property(e => e.PreKeyId).HasConversion<long>();
            entity.Property(e => e.PublicKey).IsRequired();
        });
        modelBuilder.Entity<RelayPqOneTimePreKeyEntity>(entity =>
        {
            entity.ToTable("relay_pq_onetime_prekeys");
            entity.HasKey(e => new { e.OwnerRoutingToken, e.DeviceId, e.PreKeyId });
            entity.Property(e => e.OwnerRoutingToken).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeviceId).HasConversion<long>();
            entity.Property(e => e.PreKeyId).HasConversion<long>();
            entity.Property(e => e.PublicKey).IsRequired();
            entity.Property(e => e.Signature).IsRequired();
        });
        modelBuilder.Entity<PendingMailboxRegistrationEntity>(entity =>
        {
            entity.ToTable("pending_mailbox_registrations");
            entity.HasKey(e => new { e.RelayId, e.ApplicantRoutingToken });
            entity.Property(e => e.ApplicantRoutingToken).Metadata.SetValueComparer(byteArrayComparer);
        });
        modelBuilder.Entity<LocalRelayAssociationEntity>(entity =>
        {
            entity.ToTable("local_relay_associations");
            entity.HasKey(e => new { e.RelayId, e.AuthorizedRoutingToken });
            entity.Property(e => e.AuthorizedRoutingToken).Metadata.SetValueComparer(byteArrayComparer);
        });

        // Relay Profile Slots
        modelBuilder.Entity<RelayProfileSlotEntity>(entity =>
        {
            entity.ToTable("relay_profile_slots");
            entity.HasKey(e => e.BlindedLocator);
            entity.Property(e => e.Revision).HasConversion<long>();
            entity.HasIndex(e => e.ExpiresAtUtc)
                .HasDatabaseName("ix_relay_profile_expiry");
        });

        // Relay Ledger Epochs — one head row per (ChannelId, RelayIdentityId); CAS on
        // CurrentEpoch guards concurrent CommitRosterMutation (§3.3 of postgres-sql.md)
        modelBuilder.Entity<RelayLedgerEpochEntity>(entity =>
        {
            entity.ToTable("relay_ledger_epochs");
            entity.HasKey(e => e.ChannelId);
            entity.Property(e => e.CurrentEpoch).HasConversion<long>();
            entity.HasIndex(e => e.RelayIdentityId)
                .HasDatabaseName("ix_relay_ledger_relay");
        });
        modelBuilder.Entity<RelayLedgerActiveMemberEntity>(entity =>
        {
            entity.ToTable("relay_ledger_active_members");
            entity.HasKey(e => new { e.ChannelId, e.UuidCiphertext });
            entity.Property(e => e.UuidCiphertext).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.JoinedAtEpoch).HasConversion<long>();
            entity.HasOne<RelayLedgerEpochEntity>()
                .WithMany()
                .HasForeignKey(e => e.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<RelayLedgerPendingMemberEntity>(entity =>
        {
            entity.ToTable("relay_ledger_pending_members");
            entity.HasKey(e => new { e.ChannelId, e.UuidCiphertext });
            entity.Property(e => e.UuidCiphertext).Metadata.SetValueComparer(byteArrayComparer);
            entity.HasOne<RelayLedgerEpochEntity>()
                .WithMany()
                .HasForeignKey(e => e.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Relay Server Secret Params (zkgroup issuance/verification root)
        modelBuilder.Entity<RelayServerSecretParamsEntity>(entity =>
        {
            entity.ToTable("relay_server_secret_params");
            entity.HasKey(e => e.RelayIdentityId);
        });

        // Relay ACI Identity Key Pins (blind TOFU pins, zero mailbox linkage).
        // The unique ACI primary key is the single-winner insert constraint (§3.3).
        modelBuilder.Entity<RelayAciIdentityKeyPinEntity>(entity =>
        {
            entity.ToTable("relay_aci_identity_key_pins");
            entity.HasKey(e => e.Aci);
            entity.Property(e => e.Aci).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.IdentityKey).IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });

        // Relay Mailbox Bindings — no FK to relay_registrations on Postgres: the
        // registrations table is client-side bookkeeping and is not part of the
        // relay schema (§2 client/peer-only slices of postgres-sql.md).
        modelBuilder.Entity<RelayMailboxBindingEntity>(entity =>
        {
            entity.ToTable("relay_mailbox_bindings");
            entity.HasKey(e => new { e.RelayIdentityId, e.OwnerIdentityId, e.DeviceId });
            entity.HasIndex(e => e.OwnerIdentityId);
            entity.Property(e => e.DeviceId).HasConversion<long>();
            entity.Property(e => e.RegistrationId).HasConversion<long>();
            entity.Property(e => e.RoutingToken).IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DrainToken).IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.PreviousDrainToken).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.Status).HasDefaultValue(1);
        });

        // Relay Mailbox Capabilities
        modelBuilder.Entity<RelayMailboxCapabilityEntity>(entity =>
        {
            entity.ToTable("relay_mailbox_capabilities");
            entity.HasKey(e => e.RoutingToken);
            entity.HasIndex(e => new { e.OwnerIdentityId, e.DeviceId });
            entity.Property(e => e.RoutingToken).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeviceId).HasConversion<long>();
            entity.Property(e => e.RegistrationId).HasConversion<long>();
            entity.Property(e => e.DeliveryToken).IsRequired().Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DrainToken).IsRequired().Metadata.SetValueComparer(byteArrayComparer);
        });
        modelBuilder.Entity<RelayMailboxAuthorizedTokenEntity>(entity =>
        {
            entity.ToTable("relay_mailbox_authorized_tokens");
            entity.HasKey(e => new { e.RoutingToken, e.Ordinal });
            entity.Property(e => e.RoutingToken).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeliveryToken).IsRequired().Metadata.SetValueComparer(byteArrayComparer);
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
            entity.Property(e => e.RoutingToken).Metadata.SetValueComparer(byteArrayComparer);
            entity.Property(e => e.DeviceId).HasConversion<long>();
            entity.Property(e => e.EnvelopeType).HasConversion<long>();
            entity.Property(e => e.EnvelopePayload).Metadata.SetValueComparer(byteArrayComparer);
            // DB-assigned enqueue order (BIGINT GENERATED BY DEFAULT AS IDENTITY) —
            // kills the cross-instance max+1 lost-update race on this unique index.
            entity.Property(e => e.Ordinal).UseIdentityByDefaultColumn();
            entity.HasIndex(e => new { e.RoutingToken, e.Ordinal }).IsUnique();
            entity.HasOne<RelayMailboxCapabilityEntity>()
                .WithMany()
                .HasForeignKey(e => e.RoutingToken)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Apply snake_case naming convention to all columns — verbatim parity with
        // the SQLite schema.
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
