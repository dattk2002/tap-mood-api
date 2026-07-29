using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TapMood.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddGroupOwnershipAndRoleMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerUserId",
                table: "Groups",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsSystem",
                table: "GroupRoles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Position",
                table: "GroupRoles",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("""
                UPDATE "Groups" AS g
                SET "OwnerUserId" = (
                    SELECT gm."UserId"
                    FROM "GroupMembers" AS gm
                    WHERE gm."GroupId" = g."Id"
                    ORDER BY CASE WHEN gm."Tags" ILIKE '%owner%' THEN 0 ELSE 1 END, gm."Id"
                    LIMIT 1
                )
                WHERE g."OwnerUserId" IS NULL;

                INSERT INTO "GroupRoles" ("Id", "GroupId", "Name", "Color", "IsLeader", "IsSystem", "Position")
                SELECT gen_random_uuid(), g."Id", role_data."Name", role_data."Color",
                       role_data."IsLeader", TRUE, role_data."Position"
                FROM "Groups" AS g
                CROSS JOIN (VALUES
                    ('Owner', '#FF7A3D', TRUE, 0),
                    ('Admin', '#8B5CF6', FALSE, 1),
                    ('Member', '#64748B', FALSE, 2)
                ) AS role_data("Name", "Color", "IsLeader", "Position")
                WHERE NOT EXISTS (
                    SELECT 1 FROM "GroupRoles" existing
                    WHERE existing."GroupId" = g."Id" AND lower(existing."Name") = lower(role_data."Name")
                );

                UPDATE "GroupRoles"
                SET "IsSystem" = TRUE,
                    "Position" = CASE "Name" WHEN 'Owner' THEN 0 WHEN 'Admin' THEN 1 ELSE 2 END,
                    "IsLeader" = CASE WHEN "Name" = 'Owner' THEN TRUE ELSE FALSE END
                WHERE "Name" IN ('Owner', 'Admin', 'Member');

                UPDATE "GroupMembers" AS gm
                SET "RoleId" = role."Id"
                FROM "Groups" AS g, "GroupRoles" AS role
                WHERE gm."GroupId" = g."Id"
                  AND role."GroupId" = g."Id"
                  AND role."Name" = CASE WHEN gm."UserId" = g."OwnerUserId" THEN 'Owner' ELSE 'Member' END;

                INSERT INTO "RolePermissions" ("Id", "RoleId", "Resource", "Action")
                SELECT gen_random_uuid(), role."Id", permission."Resource", permission."Action"
                FROM "GroupRoles" role
                CROSS JOIN (VALUES
                    ('group', 'update'), ('group', 'delete'), ('invite', 'create'),
                    ('settings', 'update'), ('roles', 'manage'), ('members', 'manage'),
                    ('checkins', 'moderate'), ('chat', 'moderate')
                ) AS permission("Resource", "Action")
                WHERE role."Name" = 'Owner'
                ON CONFLICT ("RoleId", "Resource", "Action") DO NOTHING;

                INSERT INTO "RolePermissions" ("Id", "RoleId", "Resource", "Action")
                SELECT gen_random_uuid(), role."Id", permission."Resource", permission."Action"
                FROM "GroupRoles" role
                CROSS JOIN (VALUES
                    ('group', 'update'), ('invite', 'create'), ('settings', 'update'),
                    ('roles', 'manage'), ('members', 'manage'),
                    ('checkins', 'moderate'), ('chat', 'moderate')
                ) AS permission("Resource", "Action")
                WHERE role."Name" = 'Admin'
                ON CONFLICT ("RoleId", "Resource", "Action") DO NOTHING;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerUserId",
                table: "Groups",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Groups_OwnerUserId",
                table: "Groups",
                column: "OwnerUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Groups_Users_OwnerUserId",
                table: "Groups",
                column: "OwnerUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Groups_Users_OwnerUserId",
                table: "Groups");

            migrationBuilder.DropIndex(
                name: "IX_Groups_OwnerUserId",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "IsSystem",
                table: "GroupRoles");

            migrationBuilder.DropColumn(
                name: "Position",
                table: "GroupRoles");
        }
    }
}
