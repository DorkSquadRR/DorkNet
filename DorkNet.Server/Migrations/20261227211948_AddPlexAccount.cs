using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddPlexAccount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PlexProgress_PlayerId_Title",
                table: "PlexProgress");

            migrationBuilder.AddColumn<string>(
                name: "Library",
                table: "PlexProgress",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "PlexAccount",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    AccountName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    AccountToken = table.Column<string>(type: "TEXT", nullable: false),
                    ServerId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ServerName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ServerUrl = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    ServerRelay = table.Column<bool>(type: "INTEGER", nullable: false),
                    ServerToken = table.Column<string>(type: "TEXT", nullable: true),
                    Libraries = table.Column<string>(type: "TEXT", nullable: true),
                    WatcherId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    WatcherName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    WatcherToken = table.Column<string>(type: "TEXT", nullable: true),
                    WatcherError = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlexAccount", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlexProgress_PlayerId_Library_Title",
                table: "PlexProgress",
                columns: new[] { "PlayerId", "Library", "Title" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlexAccount");

            migrationBuilder.DropIndex(
                name: "IX_PlexProgress_PlayerId_Library_Title",
                table: "PlexProgress");

            // Titles of two servers can have the same number: the last watched
            // one stays.
            migrationBuilder.Sql("""
                DELETE FROM "PlexProgress" WHERE EXISTS (
                    SELECT 1 FROM "PlexProgress" AS other
                    WHERE other."PlayerId" = "PlexProgress"."PlayerId" AND other."Title" = "PlexProgress"."Title"
                      AND (other."UpdatedAt" > "PlexProgress"."UpdatedAt"
                           OR other."UpdatedAt" = "PlexProgress"."UpdatedAt" AND other."Id" > "PlexProgress"."Id"));
                """);

            migrationBuilder.DropColumn(
                name: "Library",
                table: "PlexProgress");

            migrationBuilder.CreateIndex(
                name: "IX_PlexProgress_PlayerId_Title",
                table: "PlexProgress",
                columns: new[] { "PlayerId", "Title" },
                unique: true);
        }
    }
}
