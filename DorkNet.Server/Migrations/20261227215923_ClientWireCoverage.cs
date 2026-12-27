using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class ClientWireCoverage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Accessibility",
                table: "RoomScenes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DisableRoomComments",
                table: "Rooms",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EncryptVoiceChat",
                table: "Rooms",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ImageName",
                table: "RoomKeys",
                type: "TEXT",
                maxLength: 256,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "PurchaseCurrencyId",
                table: "RoomKeys",
                type: "TEXT",
                nullable: true);

            // RoomCurrencyPurchaseOffers.Order is not here: on SQLite that table is
            // created after migrations, by DatabaseBootstrap, which adds the column.

            migrationBuilder.AddColumn<string>(
                name: "AppBundleId",
                table: "PushTokens",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RegionCode",
                table: "PushTokens",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "UtcOffsetMinutes",
                table: "PushTokens",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Accessibility",
                table: "Inventions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Type",
                table: "ChatMessages",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "KickVotes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RoomInstanceId = table.Column<long>(type: "INTEGER", nullable: false),
                    TargetPlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    VoterPlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    Response = table.Column<bool>(type: "INTEGER", nullable: false),
                    StartedByPlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KickVotes", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KickVotes_RoomInstanceId_TargetPlayerId_VoterPlayerId",
                table: "KickVotes",
                columns: new[] { "RoomInstanceId", "TargetPlayerId", "VoterPlayerId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KickVotes");

            migrationBuilder.DropColumn(
                name: "Accessibility",
                table: "RoomScenes");

            migrationBuilder.DropColumn(
                name: "DisableRoomComments",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "EncryptVoiceChat",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "ImageName",
                table: "RoomKeys");

            migrationBuilder.DropColumn(
                name: "PurchaseCurrencyId",
                table: "RoomKeys");

            migrationBuilder.DropColumn(
                name: "AppBundleId",
                table: "PushTokens");

            migrationBuilder.DropColumn(
                name: "RegionCode",
                table: "PushTokens");

            migrationBuilder.DropColumn(
                name: "UtcOffsetMinutes",
                table: "PushTokens");

            migrationBuilder.DropColumn(
                name: "Accessibility",
                table: "Inventions");

            migrationBuilder.DropColumn(
                name: "Type",
                table: "ChatMessages");
        }
    }
}
