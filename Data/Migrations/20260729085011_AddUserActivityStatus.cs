using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TapMood.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUserActivityStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActivityStatus",
                table: "Users",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "online");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ActivityStatusExpiresAt",
                table: "Users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatusNote",
                table: "Users",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
            migrationBuilder.Sql("UPDATE \"Users\" SET \"ActivityStatus\" = 'online' WHERE \"ActivityStatus\" = '' OR \"ActivityStatus\" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ActivityStatus",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ActivityStatusExpiresAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "StatusNote",
                table: "Users");
        }
    }
}
