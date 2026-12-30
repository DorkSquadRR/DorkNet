using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class StoreAndRewards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PlayerInventory_PlayerId_ItemSlug",
                table: "PlayerInventory");

            migrationBuilder.AddColumn<int>(
                name: "Bottle",
                table: "PlayerInventory",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<float>(
                name: "Progress",
                table: "ObjectiveProgress",
                type: "REAL",
                nullable: false,
                defaultValue: 0f);

            migrationBuilder.CreateTable(
                name: "FreeGiftStock",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    ItemSlug = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    AddedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FreeGiftStock", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerInventory_PlayerId_ItemSlug_Bottle",
                table: "PlayerInventory",
                columns: new[] { "PlayerId", "ItemSlug", "Bottle" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FreeGiftStock_PlayerId_ItemSlug",
                table: "FreeGiftStock",
                columns: new[] { "PlayerId", "ItemSlug" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FreeGiftStock");

            migrationBuilder.DropIndex(
                name: "IX_PlayerInventory_PlayerId_ItemSlug_Bottle",
                table: "PlayerInventory");

            migrationBuilder.DropColumn(
                name: "Bottle",
                table: "PlayerInventory");

            migrationBuilder.DropColumn(
                name: "Progress",
                table: "ObjectiveProgress");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerInventory_PlayerId_ItemSlug",
                table: "PlayerInventory",
                columns: new[] { "PlayerId", "ItemSlug" },
                unique: true);
        }
    }
}
