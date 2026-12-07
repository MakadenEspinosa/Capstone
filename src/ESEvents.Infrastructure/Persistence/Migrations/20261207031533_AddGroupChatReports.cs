using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ESEvents.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGroupChatReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GroupId",
                table: "chat_reports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GroupName",
                table: "chat_reports",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GroupId",
                table: "chat_reports");

            migrationBuilder.DropColumn(
                name: "GroupName",
                table: "chat_reports");
        }
    }
}
