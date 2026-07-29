using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TapMood.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCheckInSlotsSharesAndVlogReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CheckIns_GroupId",
                table: "CheckIns");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "CheckIns",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SlotTime",
                table: "CheckIns",
                type: "character varying(5)",
                maxLength: 5,
                nullable: false,
                defaultValue: "12:00");

            migrationBuilder.AddColumn<string>(
                name: "SlotTimeZone",
                table: "CheckIns",
                type: "character varying(80)",
                maxLength: 80,
                nullable: false,
                defaultValue: "UTC");

            migrationBuilder.AddColumn<Guid>(
                name: "ReferencedCheckInId",
                table: "ChatMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CheckInSlotTimes",
                table: "AppSettings",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "CheckInShareReactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ShareId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Emoji = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckInShareReactions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CheckInShares",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    CheckInId = table.Column<Guid>(type: "uuid", nullable: false),
                    SharedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckInShares", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CheckInShares_CheckIns_CheckInId",
                        column: x => x.CheckInId,
                        principalTable: "CheckIns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CheckInShares_Users_SharedByUserId",
                        column: x => x.SharedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CheckIns_GroupId_UserId_SlotTime_CreatedAt",
                table: "CheckIns",
                columns: new[] { "GroupId", "UserId", "SlotTime", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_ReferencedCheckInId",
                table: "ChatMessages",
                column: "ReferencedCheckInId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckInShareReactions_ShareId_UserId",
                table: "CheckInShareReactions",
                columns: new[] { "ShareId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckInShares_CheckInId_SharedByUserId",
                table: "CheckInShares",
                columns: new[] { "CheckInId", "SharedByUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckInShares_GroupId_CreatedAt",
                table: "CheckInShares",
                columns: new[] { "GroupId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CheckInShares_SharedByUserId",
                table: "CheckInShares",
                column: "SharedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_ChatMessages_CheckIns_ReferencedCheckInId",
                table: "ChatMessages",
                column: "ReferencedCheckInId",
                principalTable: "CheckIns",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ChatMessages_CheckIns_ReferencedCheckInId",
                table: "ChatMessages");

            migrationBuilder.DropTable(
                name: "CheckInShareReactions");

            migrationBuilder.DropTable(
                name: "CheckInShares");

            migrationBuilder.DropIndex(
                name: "IX_CheckIns_GroupId_UserId_SlotTime_CreatedAt",
                table: "CheckIns");

            migrationBuilder.DropIndex(
                name: "IX_ChatMessages_ReferencedCheckInId",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "CheckIns");

            migrationBuilder.DropColumn(
                name: "SlotTime",
                table: "CheckIns");

            migrationBuilder.DropColumn(
                name: "SlotTimeZone",
                table: "CheckIns");

            migrationBuilder.DropColumn(
                name: "ReferencedCheckInId",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "CheckInSlotTimes",
                table: "AppSettings");

            migrationBuilder.CreateIndex(
                name: "IX_CheckIns_GroupId",
                table: "CheckIns",
                column: "GroupId");
        }
    }
}
