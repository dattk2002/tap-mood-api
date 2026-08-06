using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TapMood.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMultiRoleModeratorAndRoleIcons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IconEmoji",
                table: "GroupRoles",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IconPublicId",
                table: "GroupRoles",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IconUrl",
                table: "GroupRoles",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "GroupMemberRoles",
                columns: table => new
                {
                    GroupMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AssignedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupMemberRoles", x => new { x.GroupMemberId, x.RoleId });
                    table.ForeignKey(
                        name: "FK_GroupMemberRoles_GroupMembers_GroupMemberId",
                        column: x => x.GroupMemberId,
                        principalTable: "GroupMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GroupMemberRoles_GroupRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "GroupRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GroupMemberRoles_RoleId",
                table: "GroupMemberRoles",
                column: "RoleId");

            migrationBuilder.Sql(
                """
                INSERT INTO "GroupMemberRoles" ("GroupMemberId", "RoleId", "AssignedAt", "AssignedByUserId")
                SELECT "Id", "RoleId", NOW(), NULL
                FROM "GroupMembers"
                WHERE "RoleId" IS NOT NULL
                ON CONFLICT ("GroupMemberId", "RoleId") DO NOTHING;

                UPDATE "GroupRoles"
                SET "Position" = 3
                WHERE "IsSystem" = TRUE AND "Name" = 'Member';

                INSERT INTO "GroupRoles"
                    ("Id", "GroupId", "Name", "Color", "IsLeader", "IsSystem", "Position")
                SELECT
                    (
                        SUBSTRING(MD5("Id"::text || ':moderator'), 1, 8) || '-' ||
                        SUBSTRING(MD5("Id"::text || ':moderator'), 9, 4) || '-' ||
                        SUBSTRING(MD5("Id"::text || ':moderator'), 13, 4) || '-' ||
                        SUBSTRING(MD5("Id"::text || ':moderator'), 17, 4) || '-' ||
                        SUBSTRING(MD5("Id"::text || ':moderator'), 21, 12)
                    )::uuid,
                    "Id", 'Moderator', '#0EA5E9', FALSE, TRUE, 2
                FROM "Groups"
                ON CONFLICT ("GroupId", "Name") DO NOTHING;

                INSERT INTO "RolePermissions" ("Id", "RoleId", "Resource", "Action")
                SELECT
                    (
                        SUBSTRING(MD5(role."Id"::text || ':' || permission.value), 1, 8) || '-' ||
                        SUBSTRING(MD5(role."Id"::text || ':' || permission.value), 9, 4) || '-' ||
                        SUBSTRING(MD5(role."Id"::text || ':' || permission.value), 13, 4) || '-' ||
                        SUBSTRING(MD5(role."Id"::text || ':' || permission.value), 17, 4) || '-' ||
                        SUBSTRING(MD5(role."Id"::text || ':' || permission.value), 21, 12)
                    )::uuid,
                    role."Id",
                    SPLIT_PART(permission.value, ':', 1),
                    SPLIT_PART(permission.value, ':', 2)
                FROM "GroupRoles" role
                CROSS JOIN (VALUES
                    ('invite:create'),
                    ('roles:manage'),
                    ('members:manage'),
                    ('checkins:moderate'),
                    ('chat:moderate'),
                    ('ai:invoke')
                ) AS permission(value)
                WHERE role."IsSystem" = TRUE AND role."Name" = 'Moderator'
                ON CONFLICT ("RoleId", "Resource", "Action") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GroupMemberRoles");

            migrationBuilder.DropColumn(
                name: "IconEmoji",
                table: "GroupRoles");

            migrationBuilder.DropColumn(
                name: "IconPublicId",
                table: "GroupRoles");

            migrationBuilder.DropColumn(
                name: "IconUrl",
                table: "GroupRoles");
        }
    }
}
