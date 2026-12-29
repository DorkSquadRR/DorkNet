using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddPlexProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlexProgress",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    Title = table.Column<long>(type: "INTEGER", nullable: false),
                    Show = table.Column<long>(type: "INTEGER", nullable: true),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    Watched = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlexProgress", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlexProgress_PlayerId_Title",
                table: "PlexProgress",
                columns: new[] { "PlayerId", "Title" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlexProgress_PlayerId_UpdatedAt",
                table: "PlexProgress",
                columns: new[] { "PlayerId", "UpdatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlexProgress");
        }
    }
}
