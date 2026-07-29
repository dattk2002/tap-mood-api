using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TapMood.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddGeminiChatSystemActor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSystem",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""
                INSERT INTO "RolePermissions" ("Id", "RoleId", "Resource", "Action")
                SELECT gen_random_uuid(), role."Id", 'ai', 'invoke'
                FROM "GroupRoles" role
                WHERE role."Name" IN ('Owner', 'Admin', 'Member')
                ON CONFLICT ("RoleId", "Resource", "Action") DO NOTHING;
                """);

            migrationBuilder.AddColumn<string>(
                name: "AiModel",
                table: "ChatMessages",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiRequestId",
                table: "ChatMessages",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AiRequestedByUserId",
                table: "ChatMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsAiGenerated",
                table: "ChatMessages",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "RolePermissions"
                WHERE "Resource" = 'ai' AND "Action" = 'invoke';
                """);
            migrationBuilder.DropColumn(
                name: "IsSystem",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AiModel",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "AiRequestId",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "AiRequestedByUserId",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "IsAiGenerated",
                table: "ChatMessages");
        }
    }
}
