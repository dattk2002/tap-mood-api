using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TapMood.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddChatGifProviderMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PreviewUrl",
                table: "ChatMedia",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Provider",
                table: "ChatMedia",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderMediaId",
                table: "ChatMedia",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProviderMetadataRefreshedAt",
                table: "ChatMedia",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatMedia_Provider_ProviderMediaId",
                table: "ChatMedia",
                columns: new[] { "Provider", "ProviderMediaId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChatMedia_Provider_ProviderMediaId",
                table: "ChatMedia");

            migrationBuilder.DropColumn(
                name: "PreviewUrl",
                table: "ChatMedia");

            migrationBuilder.DropColumn(
                name: "Provider",
                table: "ChatMedia");

            migrationBuilder.DropColumn(
                name: "ProviderMediaId",
                table: "ChatMedia");

            migrationBuilder.DropColumn(
                name: "ProviderMetadataRefreshedAt",
                table: "ChatMedia");
        }
    }
}
