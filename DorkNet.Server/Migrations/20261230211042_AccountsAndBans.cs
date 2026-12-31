using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class AccountsAndBans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BanCategory",
                table: "Players",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "BanReason",
                table: "Players",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BannedAt",
                table: "Players",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletionRequestedAt",
                table: "Players",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequirePassword",
                table: "Players",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "PlatformId",
                table: "PlayerDevices",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "PlayerWarnings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    ModeratorId = table.Column<long>(type: "INTEGER", nullable: false),
                    ReportCategory = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayReason = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ModeratorNote = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    AcknowledgedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerWarnings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerWarnings_PlayerId",
                table: "PlayerWarnings",
                column: "PlayerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlayerWarnings");

            migrationBuilder.DropColumn(
                name: "BanCategory",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "BanReason",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "BannedAt",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "DeletionRequestedAt",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "RequirePassword",
                table: "Players");

            migrationBuilder.DropColumn(
                name: "PlatformId",
                table: "PlayerDevices");
        }
    }
}
