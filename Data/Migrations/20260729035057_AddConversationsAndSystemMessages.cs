using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TapMood.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddConversationsAndSystemMessages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ConversationId",
                table: "ChatMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SystemDataJson",
                table: "ChatMessages",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SystemKey",
                table: "ChatMessages",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Conversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    DirectKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Conversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Conversations_Groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ConversationParticipants",
                columns: table => new
                {
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    JoinedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConversationParticipants", x => new { x.ConversationId, x.UserId });
                    table.ForeignKey(
                        name: "FK_ConversationParticipants_Conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "Conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ConversationParticipants_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_ConversationId_CreatedAt",
                table: "ChatMessages",
                columns: new[] { "ConversationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ConversationParticipants_UserId",
                table: "ConversationParticipants",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_GroupId_Type_DirectKey",
                table: "Conversations",
                columns: new[] { "GroupId", "Type", "DirectKey" },
                unique: true);

            migrationBuilder.Sql(
                """
                INSERT INTO "Conversations" ("Id", "GroupId", "Type", "DirectKey", "CreatedAt")
                SELECT
                    (
                        SUBSTRING(MD5(g."Id"::text || ':group'), 1, 8) || '-' ||
                        SUBSTRING(MD5(g."Id"::text || ':group'), 9, 4) || '-' ||
                        SUBSTRING(MD5(g."Id"::text || ':group'), 13, 4) || '-' ||
                        SUBSTRING(MD5(g."Id"::text || ':group'), 17, 4) || '-' ||
                        SUBSTRING(MD5(g."Id"::text || ':group'), 21, 12)
                    )::uuid,
                    g."Id", 'group', NULL, g."CreatedAt"
                FROM "Groups" g;

                INSERT INTO "ConversationParticipants" ("ConversationId", "UserId", "JoinedAt")
                SELECT c."Id", m."UserId", COALESCE(m."LastCheckInAt", c."CreatedAt")
                FROM "Conversations" c
                JOIN "GroupMembers" m ON m."GroupId" = c."GroupId"
                WHERE c."Type" = 'group'
                ON CONFLICT ("ConversationId", "UserId") DO NOTHING;

                UPDATE "ChatMessages" m
                SET "ConversationId" = c."Id"
                FROM "Conversations" c
                WHERE m."GroupId" = c."GroupId"
                  AND m."RecipientUserId" IS NULL
                  AND c."Type" = 'group';

                WITH private_pairs AS (
                    SELECT
                        m."GroupId",
                        LEAST(m."UserId"::text, m."RecipientUserId"::text) || ':' ||
                        GREATEST(m."UserId"::text, m."RecipientUserId"::text) AS direct_key,
                        MIN(m."CreatedAt") AS created_at
                    FROM "ChatMessages" m
                    WHERE m."RecipientUserId" IS NOT NULL
                    GROUP BY m."GroupId",
                        LEAST(m."UserId"::text, m."RecipientUserId"::text),
                        GREATEST(m."UserId"::text, m."RecipientUserId"::text)
                )
                INSERT INTO "Conversations" ("Id", "GroupId", "Type", "DirectKey", "CreatedAt")
                SELECT
                    (
                        SUBSTRING(MD5(p."GroupId"::text || ':private:' || p.direct_key), 1, 8) || '-' ||
                        SUBSTRING(MD5(p."GroupId"::text || ':private:' || p.direct_key), 9, 4) || '-' ||
                        SUBSTRING(MD5(p."GroupId"::text || ':private:' || p.direct_key), 13, 4) || '-' ||
                        SUBSTRING(MD5(p."GroupId"::text || ':private:' || p.direct_key), 17, 4) || '-' ||
                        SUBSTRING(MD5(p."GroupId"::text || ':private:' || p.direct_key), 21, 12)
                    )::uuid,
                    p."GroupId", 'private', p.direct_key, p.created_at
                FROM private_pairs p;

                UPDATE "ChatMessages" m
                SET "ConversationId" = c."Id"
                FROM "Conversations" c
                WHERE m."GroupId" = c."GroupId"
                  AND m."RecipientUserId" IS NOT NULL
                  AND c."Type" = 'private'
                  AND c."DirectKey" =
                      LEAST(m."UserId"::text, m."RecipientUserId"::text) || ':' ||
                      GREATEST(m."UserId"::text, m."RecipientUserId"::text);

                INSERT INTO "ConversationParticipants" ("ConversationId", "UserId", "JoinedAt")
                SELECT c."Id", SPLIT_PART(c."DirectKey", ':', 1)::uuid, c."CreatedAt"
                FROM "Conversations" c WHERE c."Type" = 'private'
                UNION ALL
                SELECT c."Id", SPLIT_PART(c."DirectKey", ':', 2)::uuid, c."CreatedAt"
                FROM "Conversations" c WHERE c."Type" = 'private'
                ON CONFLICT ("ConversationId", "UserId") DO NOTHING;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_ChatMessages_Conversations_ConversationId",
                table: "ChatMessages",
                column: "ConversationId",
                principalTable: "Conversations",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ChatMessages_Conversations_ConversationId",
                table: "ChatMessages");

            migrationBuilder.DropTable(
                name: "ConversationParticipants");

            migrationBuilder.DropTable(
                name: "Conversations");

            migrationBuilder.DropIndex(
                name: "IX_ChatMessages_ConversationId_CreatedAt",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "ConversationId",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "SystemDataJson",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "SystemKey",
                table: "ChatMessages");
        }
    }
}
