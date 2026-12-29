using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class AdminGiftRequestId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "RequestId",
                table: "GiftPackages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_GiftPackages_RecipientPlayerId_RequestId",
                table: "GiftPackages",
                columns: new[] { "RecipientPlayerId", "RequestId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_GiftPackages_RecipientPlayerId_RequestId",
                table: "GiftPackages");

            migrationBuilder.DropColumn(
                name: "RequestId",
                table: "GiftPackages");
        }
    }
}
