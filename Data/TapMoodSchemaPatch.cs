using Microsoft.EntityFrameworkCore;

namespace TapMood.Api.Data;

public static class TapMoodSchemaPatch
{
    public static async Task ApplyAsync(TapMoodDbContext db)
    {
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "Users"
                ADD COLUMN IF NOT EXISTS "PasswordHash" character varying(400) NOT NULL DEFAULT '-',
                ADD COLUMN IF NOT EXISTS "AuthProvider" character varying(40) NOT NULL DEFAULT 'password',
                ADD COLUMN IF NOT EXISTS "ShareLocationOnVlogMap" boolean NOT NULL DEFAULT true;

            ALTER TABLE "Users"
                ADD COLUMN IF NOT EXISTS "Username" character varying(20) NULL,
                ADD COLUMN IF NOT EXISTS "DateOfBirth" date NULL,
                ADD COLUMN IF NOT EXISTS "Pronouns" character varying(24) NULL,
                ADD COLUMN IF NOT EXISTS "PhoneNumber" character varying(20) NULL,
                ADD COLUMN IF NOT EXISTS "PhoneVerified" boolean NOT NULL DEFAULT false,
                ADD COLUMN IF NOT EXISTS "Bio" character varying(100) NULL,
                ADD COLUMN IF NOT EXISTS "TimeZone" character varying(80) NULL,
                ADD COLUMN IF NOT EXISTS "Language" character varying(12) NULL,
                ADD COLUMN IF NOT EXISTS "City" character varying(100) NULL,
                ADD COLUMN IF NOT EXISTS "CountryCode" character varying(2) NULL,
                ADD COLUMN IF NOT EXISTS "AvatarPreset" character varying(80) NULL;

            ALTER TABLE "Users"
                ADD COLUMN IF NOT EXISTS "HideActiveStatus" boolean NOT NULL DEFAULT false,
                ADD COLUMN IF NOT EXISTS "LastActiveAt" timestamp with time zone NULL,
                ADD COLUMN IF NOT EXISTS "DarkMode" boolean NOT NULL DEFAULT false,
                ADD COLUMN IF NOT EXISTS "AvatarPublicId" character varying(300) NULL;

            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_Username"
                ON "Users" ("Username") WHERE "Username" IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_PhoneNumber"
                ON "Users" ("PhoneNumber") WHERE "PhoneNumber" IS NOT NULL;

            ALTER TABLE "CheckIns"
                ALTER COLUMN "Latitude" DROP NOT NULL,
                ALTER COLUMN "Longitude" DROP NOT NULL,
                ADD COLUMN IF NOT EXISTS "CloudinaryPublicId" character varying(300) NULL,
                ADD COLUMN IF NOT EXISTS "CloudinaryResourceType" character varying(12) NULL,
                ADD COLUMN IF NOT EXISTS "MediaStatus" character varying(24) NOT NULL DEFAULT 'ready',
                ADD COLUMN IF NOT EXISTS "MediaWidth" integer NULL,
                ADD COLUMN IF NOT EXISTS "MediaHeight" integer NULL,
                ADD COLUMN IF NOT EXISTS "MediaDurationMs" bigint NULL,
                ADD COLUMN IF NOT EXISTS "MediaBytes" bigint NULL;

            ALTER TABLE "GroupMembers"
                ADD COLUMN IF NOT EXISTS "Nickname" character varying(80) NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS "Tags" character varying(240) NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS "RoleId" uuid NULL;

            ALTER TABLE "ChatMessages"
                ADD COLUMN IF NOT EXISTS "RecipientUserId" uuid NULL,
                ADD COLUMN IF NOT EXISTS "ReplyToMessageId" uuid NULL,
                ADD COLUMN IF NOT EXISTS "IsRecalled" boolean NOT NULL DEFAULT false;

            CREATE TABLE IF NOT EXISTS "ChatMedia" (
                "Id" uuid NOT NULL, "MessageId" uuid NOT NULL,
                "Url" character varying(500) NOT NULL, "PublicId" character varying(300) NOT NULL,
                "MediaType" character varying(12) NOT NULL, "FileName" character varying(240) NOT NULL,
                "SizeBytes" bigint NOT NULL, CONSTRAINT "PK_ChatMedia" PRIMARY KEY ("Id")
            );
            ALTER TABLE "ChatMedia"
                ADD COLUMN IF NOT EXISTS "Status" character varying(24) NOT NULL DEFAULT 'ready',
                ADD COLUMN IF NOT EXISTS "Width" integer NULL,
                ADD COLUMN IF NOT EXISTS "Height" integer NULL,
                ADD COLUMN IF NOT EXISTS "DurationMs" bigint NULL;
            CREATE TABLE IF NOT EXISTS "ChatReactions" (
                "Id" uuid NOT NULL, "MessageId" uuid NOT NULL, "UserId" uuid NOT NULL,
                "Emoji" character varying(8) NOT NULL, CONSTRAINT "PK_ChatReactions" PRIMARY KEY ("Id")
            );
            CREATE TABLE IF NOT EXISTS "PendingMediaUploads" (
                "Id" uuid NOT NULL, "UserId" uuid NOT NULL,
                "PublicId" character varying(300) NOT NULL,
                "ResourceType" character varying(12) NOT NULL,
                "Url" character varying(500) NOT NULL,
                "SizeBytes" bigint NOT NULL,
                "Width" integer NULL, "Height" integer NULL, "DurationMs" bigint NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "CommittedAt" timestamp with time zone NULL,
                CONSTRAINT "PK_PendingMediaUploads" PRIMARY KEY ("Id")
            );
            CREATE TABLE IF NOT EXISTS "ChatMessagePins" (
                "Id" uuid NOT NULL, "MessageId" uuid NOT NULL, "UserId" uuid NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL, CONSTRAINT "PK_ChatMessagePins" PRIMARY KEY ("Id")
            );
            CREATE TABLE IF NOT EXISTS "ChatMessageHidden" (
                "Id" uuid NOT NULL, "MessageId" uuid NOT NULL, "UserId" uuid NOT NULL,
                CONSTRAINT "PK_ChatMessageHidden" PRIMARY KEY ("Id")
            );
            CREATE TABLE IF NOT EXISTS "CheckInReactions" (
                "Id" uuid NOT NULL, "CheckInId" uuid NOT NULL, "UserId" uuid NOT NULL,
                "Emoji" character varying(8) NOT NULL, CONSTRAINT "PK_CheckInReactions" PRIMARY KEY ("Id")
            );
            CREATE TABLE IF NOT EXISTS "CheckInComments" (
                "Id" uuid NOT NULL, "CheckInId" uuid NOT NULL, "UserId" uuid NOT NULL,
                "Content" character varying(500) NOT NULL, "CreatedAt" timestamp with time zone NOT NULL,
                CONSTRAINT "PK_CheckInComments" PRIMARY KEY ("Id")
            );

            ALTER TABLE "AppSettings"
                ADD COLUMN IF NOT EXISTS "GroupId" uuid NULL;

            CREATE TABLE IF NOT EXISTS "GroupRoles" (
                "Id" uuid NOT NULL,
                "GroupId" uuid NOT NULL,
                "Name" character varying(80) NOT NULL,
                "Color" character varying(16) NOT NULL,
                "IsLeader" boolean NOT NULL,
                CONSTRAINT "PK_GroupRoles" PRIMARY KEY ("Id")
            );

            CREATE TABLE IF NOT EXISTS "RolePermissions" (
                "Id" uuid NOT NULL,
                "RoleId" uuid NOT NULL,
                "Resource" character varying(80) NOT NULL,
                "Action" character varying(40) NOT NULL,
                CONSTRAINT "PK_RolePermissions" PRIMARY KEY ("Id")
            );

            CREATE TABLE IF NOT EXISTS "GroupEmojis" (
                "Id" uuid NOT NULL,
                "GroupId" uuid NOT NULL,
                "Name" character varying(80) NOT NULL,
                "Value" character varying(400) NOT NULL,
                "Type" character varying(24) NOT NULL,
                CONSTRAINT "PK_GroupEmojis" PRIMARY KEY ("Id")
            );

            CREATE TABLE IF NOT EXISTS "GroupInvites" (
                "Id" uuid NOT NULL,
                "GroupId" uuid NOT NULL,
                "CreatedByUserId" uuid NOT NULL,
                "Token" character varying(80) NOT NULL,
                "EmailOrPhone" character varying(120) NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "ExpiresAt" timestamp with time zone NOT NULL,
                "AcceptedAt" timestamp with time zone NULL,
                "AcceptedByUserId" uuid NULL,
                CONSTRAINT "PK_GroupInvites" PRIMARY KEY ("Id")
            );

            CREATE TABLE IF NOT EXISTS "ChatMessageReads" (
                "Id" uuid NOT NULL,
                "MessageId" uuid NOT NULL,
                "UserId" uuid NOT NULL,
                "ReadAt" timestamp with time zone NULL,
                CONSTRAINT "PK_ChatMessageReads" PRIMARY KEY ("Id")
            );

            CREATE TABLE IF NOT EXISTS "MoodSyncMessages" (
                "Id" uuid NOT NULL,
                "GroupId" uuid NOT NULL,
                "UserId" uuid NOT NULL,
                "Content" character varying(4000) NOT NULL,
                "IsUser" boolean NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                CONSTRAINT "PK_MoodSyncMessages" PRIMARY KEY ("Id")
            );
            CREATE TABLE IF NOT EXISTS "ChatThemes" (
                "Id" uuid NOT NULL, "GroupId" uuid NOT NULL,
                "UserAId" uuid NULL, "UserBId" uuid NULL,
                "ThemeKey" character varying(24) NOT NULL,
                "UpdatedByUserId" uuid NOT NULL,
                "UpdatedAt" timestamp with time zone NOT NULL,
                CONSTRAINT "PK_ChatThemes" PRIMARY KEY ("Id")
            );

            CREATE UNIQUE INDEX IF NOT EXISTS "IX_GroupRoles_GroupId_Name"
                ON "GroupRoles" ("GroupId", "Name");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_RolePermissions_RoleId_Resource_Action"
                ON "RolePermissions" ("RoleId", "Resource", "Action");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_GroupEmojis_GroupId_Name"
                ON "GroupEmojis" ("GroupId", "Name");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_GroupInvites_Token"
                ON "GroupInvites" ("Token");
            CREATE INDEX IF NOT EXISTS "IX_GroupInvites_GroupId_EmailOrPhone"
                ON "GroupInvites" ("GroupId", "EmailOrPhone");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_AppSettings_GroupId"
                ON "AppSettings" ("GroupId")
                WHERE "GroupId" IS NOT NULL;
            CREATE INDEX IF NOT EXISTS "IX_ChatMessages_GroupId_UserId_RecipientUserId"
                ON "ChatMessages" ("GroupId", "UserId", "RecipientUserId");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatMessageReads_MessageId_UserId"
                ON "ChatMessageReads" ("MessageId", "UserId");
            CREATE INDEX IF NOT EXISTS "IX_ChatMessageReads_UserId_ReadAt"
                ON "ChatMessageReads" ("UserId", "ReadAt");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatReactions_MessageId_UserId" ON "ChatReactions" ("MessageId", "UserId");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_PendingMediaUploads_PublicId" ON "PendingMediaUploads" ("PublicId");
            CREATE INDEX IF NOT EXISTS "IX_PendingMediaUploads_UserId_CreatedAt" ON "PendingMediaUploads" ("UserId", "CreatedAt");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatMessagePins_MessageId_UserId" ON "ChatMessagePins" ("MessageId", "UserId");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatMessageHidden_MessageId_UserId" ON "ChatMessageHidden" ("MessageId", "UserId");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_CheckInReactions_CheckInId_UserId" ON "CheckInReactions" ("CheckInId", "UserId");
            CREATE INDEX IF NOT EXISTS "IX_CheckInComments_CheckInId_CreatedAt" ON "CheckInComments" ("CheckInId", "CreatedAt");
            CREATE INDEX IF NOT EXISTS "IX_MoodSyncMessages_GroupId_UserId_CreatedAt" ON "MoodSyncMessages" ("GroupId", "UserId", "CreatedAt");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatThemes_GroupId_UserAId_UserBId" ON "ChatThemes" ("GroupId", "UserAId", "UserBId") NULLS NOT DISTINCT;
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatThemes_GroupOnly" ON "ChatThemes" ("GroupId") WHERE "UserAId" IS NULL AND "UserBId" IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatThemes_Private" ON "ChatThemes" ("GroupId", "UserAId", "UserBId") WHERE "UserAId" IS NOT NULL AND "UserBId" IS NOT NULL;
            """);
    }
}
