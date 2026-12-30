using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Percolator.Infrastructure.Postgres.Migrations;

/// <inheritdoc />
public partial class _20261230201144_AddMailboxCapabilityIdentityKey : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "identity_key",
            table: "relay_mailbox_capabilities",
            type: "bytea",
            nullable: false,
            defaultValue: new byte[0]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "identity_key",
            table: "relay_mailbox_capabilities");
    }
}
