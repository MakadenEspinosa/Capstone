using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ESEvents.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScopeEventNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CompanyId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecipientUserId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE outbox_messages
                SET "FailedAtUtc" = CURRENT_TIMESTAMP,
                    "UpdatedAtUtc" = CURRENT_TIMESTAMP,
                    "LastError" = 'Canceled: legacy notification has no company or recipient account.'
                WHERE "SentAtUtc" IS NULL AND "FailedAtUtc" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CompanyId",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "RecipientUserId",
                table: "outbox_messages");
        }
    }
}
