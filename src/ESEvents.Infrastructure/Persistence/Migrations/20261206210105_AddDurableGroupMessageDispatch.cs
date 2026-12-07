using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ESEvents.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDurableGroupMessageDispatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastQueuedTimestamp",
                table: "group_conversations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "group_message_dispatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderId = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Content = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Timestamp = table.Column<long>(type: "bigint", nullable: false),
                    Recipients = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    DeliveryCompleted = table.Column<bool>(type: "boolean", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_group_message_dispatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_group_message_dispatches_group_conversations_GroupId_Compan~",
                        columns: x => new { x.GroupId, x.CompanyId },
                        principalTable: "group_conversations",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_group_message_dispatches_CompanyId_GroupId_Timestamp",
                table: "group_message_dispatches",
                columns: new[] { "CompanyId", "GroupId", "Timestamp" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_group_message_dispatches_GroupId_CompanyId",
                table: "group_message_dispatches",
                columns: new[] { "GroupId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_group_message_dispatches_Status_DeliveryCompleted_NextAttem~",
                table: "group_message_dispatches",
                columns: new[] { "Status", "DeliveryCompleted", "NextAttemptAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "group_message_dispatches");

            migrationBuilder.DropColumn(
                name: "LastQueuedTimestamp",
                table: "group_conversations");
        }
    }
}
