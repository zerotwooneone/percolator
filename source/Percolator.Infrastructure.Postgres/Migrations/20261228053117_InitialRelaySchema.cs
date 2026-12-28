using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Percolator.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class InitialRelaySchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "local_relay_associations",
                columns: table => new
                {
                    relay_id = table.Column<string>(type: "text", nullable: false),
                    authorized_routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_local_relay_associations", x => new { x.relay_id, x.authorized_routing_token });
                });

            migrationBuilder.CreateTable(
                name: "pending_mailbox_registrations",
                columns: table => new
                {
                    relay_id = table.Column<string>(type: "text", nullable: false),
                    applicant_routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    requested_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_mailbox_registrations", x => new { x.relay_id, x.applicant_routing_token });
                });

            migrationBuilder.CreateTable(
                name: "relay_aci_identity_key_pins",
                columns: table => new
                {
                    aci = table.Column<byte[]>(type: "bytea", nullable: false),
                    identity_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    pinned_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_aci_identity_key_pins", x => x.aci);
                });

            migrationBuilder.CreateTable(
                name: "relay_ledger_epochs",
                columns: table => new
                {
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relay_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    current_epoch = table.Column<long>(type: "bigint", nullable: false),
                    encrypted_title = table.Column<byte[]>(type: "bytea", nullable: false),
                    encrypted_disappearing_timer = table.Column<byte[]>(type: "bytea", nullable: false),
                    zk_public_params = table.Column<byte[]>(type: "bytea", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_ledger_epochs", x => x.channel_id);
                });

            migrationBuilder.CreateTable(
                name: "relay_mailbox_bindings",
                columns: table => new
                {
                    relay_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    registration_id = table.Column<long>(type: "bigint", nullable: false),
                    routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    drain_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    previous_drain_token = table.Column<byte[]>(type: "bytea", nullable: true),
                    linked_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    mailbox_provisioned_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false, defaultValue: 1)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_mailbox_bindings", x => new { x.relay_identity_id, x.owner_identity_id, x.device_id });
                });

            migrationBuilder.CreateTable(
                name: "relay_mailbox_capabilities",
                columns: table => new
                {
                    routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    owner_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    registration_id = table.Column<long>(type: "bigint", nullable: false),
                    delivery_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    drain_token = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_mailbox_capabilities", x => x.routing_token);
                });

            migrationBuilder.CreateTable(
                name: "relay_onetime_prekeys",
                columns: table => new
                {
                    owner_routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    pre_key_id = table.Column<long>(type: "bigint", nullable: false),
                    public_key = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_onetime_prekeys", x => new { x.owner_routing_token, x.device_id, x.pre_key_id });
                });

            migrationBuilder.CreateTable(
                name: "relay_pq_onetime_prekeys",
                columns: table => new
                {
                    owner_routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    pre_key_id = table.Column<long>(type: "bigint", nullable: false),
                    public_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    signature = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_pq_onetime_prekeys", x => new { x.owner_routing_token, x.device_id, x.pre_key_id });
                });

            migrationBuilder.CreateTable(
                name: "relay_prekeys",
                columns: table => new
                {
                    routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    registration_id = table.Column<long>(type: "bigint", nullable: false),
                    identity_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    signed_pre_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    signed_pre_key_signature = table.Column<byte[]>(type: "bytea", nullable: false),
                    signed_pre_key_id = table.Column<long>(type: "bigint", nullable: false),
                    pq_last_resort_key_id = table.Column<long>(type: "bigint", nullable: false),
                    pq_last_resort_public_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    pq_last_resort_signature = table.Column<byte[]>(type: "bytea", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_prekeys", x => new { x.routing_token, x.device_id });
                });

            migrationBuilder.CreateTable(
                name: "relay_profile_slots",
                columns: table => new
                {
                    blinded_locator = table.Column<byte[]>(type: "bytea", nullable: false),
                    write_token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    ciphertext = table.Column<byte[]>(type: "bytea", nullable: false),
                    nonce = table.Column<byte[]>(type: "bytea", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_profile_slots", x => x.blinded_locator);
                });

            migrationBuilder.CreateTable(
                name: "relay_server_secret_params",
                columns: table => new
                {
                    relay_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    secret_params = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_server_secret_params", x => x.relay_identity_id);
                });

            migrationBuilder.CreateTable(
                name: "vault_identity_keys",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    private_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    public_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    profile_key = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vault_identity_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "relay_ledger_active_members",
                columns: table => new
                {
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uuid_ciphertext = table.Column<byte[]>(type: "bytea", nullable: false),
                    role = table.Column<int>(type: "integer", nullable: false),
                    joined_at_epoch = table.Column<long>(type: "bigint", nullable: false),
                    joined_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    encrypted_profile_credential = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_ledger_active_members", x => new { x.channel_id, x.uuid_ciphertext });
                    table.ForeignKey(
                        name: "FK_relay_ledger_active_members_relay_ledger_epochs_channel_id",
                        column: x => x.channel_id,
                        principalTable: "relay_ledger_epochs",
                        principalColumn: "channel_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "relay_ledger_pending_members",
                columns: table => new
                {
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uuid_ciphertext = table.Column<byte[]>(type: "bytea", nullable: false),
                    role = table.Column<int>(type: "integer", nullable: false),
                    added_by_ciphertext = table.Column<byte[]>(type: "bytea", nullable: false),
                    invited_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_ledger_pending_members", x => new { x.channel_id, x.uuid_ciphertext });
                    table.ForeignKey(
                        name: "FK_relay_ledger_pending_members_relay_ledger_epochs_channel_id",
                        column: x => x.channel_id,
                        principalTable: "relay_ledger_epochs",
                        principalColumn: "channel_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "relay_mailbox_authorized_tokens",
                columns: table => new
                {
                    routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    delivery_token = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_mailbox_authorized_tokens", x => new { x.routing_token, x.ordinal });
                    table.ForeignKey(
                        name: "FK_relay_mailbox_authorized_tokens_relay_mailbox_capabilities_~",
                        column: x => x.routing_token,
                        principalTable: "relay_mailbox_capabilities",
                        principalColumn: "routing_token",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "relay_queued_envelopes",
                columns: table => new
                {
                    queue_id = table.Column<string>(type: "text", nullable: false),
                    routing_token = table.Column<byte[]>(type: "bytea", nullable: false),
                    owner_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<long>(type: "bigint", nullable: false),
                    ordinal = table.Column<long>(type: "bigint", nullable: false),
                    envelope_payload = table.Column<byte[]>(type: "bytea", nullable: false),
                    envelope_type = table.Column<long>(type: "bigint", nullable: false),
                    enqueued_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_relay_queued_envelopes", x => x.queue_id);
                    table.ForeignKey(
                        name: "FK_relay_queued_envelopes_relay_mailbox_capabilities_routing_t~",
                        column: x => x.routing_token,
                        principalTable: "relay_mailbox_capabilities",
                        principalColumn: "routing_token",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_relay_ledger_relay",
                table: "relay_ledger_epochs",
                column: "relay_identity_id");

            migrationBuilder.CreateIndex(
                name: "IX_relay_mailbox_bindings_owner_identity_id",
                table: "relay_mailbox_bindings",
                column: "owner_identity_id");

            migrationBuilder.CreateIndex(
                name: "IX_relay_mailbox_capabilities_owner_identity_id_device_id",
                table: "relay_mailbox_capabilities",
                columns: new[] { "owner_identity_id", "device_id" });

            migrationBuilder.CreateIndex(
                name: "ix_relay_prekeys_identity_key",
                table: "relay_prekeys",
                column: "identity_key");

            migrationBuilder.CreateIndex(
                name: "ix_relay_prekeys_updated",
                table: "relay_prekeys",
                column: "updated_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_relay_profile_expiry",
                table: "relay_profile_slots",
                column: "expires_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_relay_queued_envelopes_owner_identity_id_device_id",
                table: "relay_queued_envelopes",
                columns: new[] { "owner_identity_id", "device_id" });

            migrationBuilder.CreateIndex(
                name: "IX_relay_queued_envelopes_routing_token_ordinal",
                table: "relay_queued_envelopes",
                columns: new[] { "routing_token", "ordinal" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "local_relay_associations");

            migrationBuilder.DropTable(
                name: "pending_mailbox_registrations");

            migrationBuilder.DropTable(
                name: "relay_aci_identity_key_pins");

            migrationBuilder.DropTable(
                name: "relay_ledger_active_members");

            migrationBuilder.DropTable(
                name: "relay_ledger_pending_members");

            migrationBuilder.DropTable(
                name: "relay_mailbox_authorized_tokens");

            migrationBuilder.DropTable(
                name: "relay_mailbox_bindings");

            migrationBuilder.DropTable(
                name: "relay_onetime_prekeys");

            migrationBuilder.DropTable(
                name: "relay_pq_onetime_prekeys");

            migrationBuilder.DropTable(
                name: "relay_prekeys");

            migrationBuilder.DropTable(
                name: "relay_profile_slots");

            migrationBuilder.DropTable(
                name: "relay_queued_envelopes");

            migrationBuilder.DropTable(
                name: "relay_server_secret_params");

            migrationBuilder.DropTable(
                name: "vault_identity_keys");

            migrationBuilder.DropTable(
                name: "relay_ledger_epochs");

            migrationBuilder.DropTable(
                name: "relay_mailbox_capabilities");
        }
    }
}
