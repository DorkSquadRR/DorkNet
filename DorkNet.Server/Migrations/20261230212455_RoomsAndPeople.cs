using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class RoomsAndPeople : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Cheers_FromPlayerId_TargetPlayerId_TargetRoomId_TargetPhotoId_Type",
                table: "Cheers");

            migrationBuilder.AddColumn<int>(
                name: "Accessibility",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<long>(
                name: "BroadcastingRoomInstanceId",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CanRequestBroadcastPermissions",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "ClubId",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DefaultBroadcastPermissions",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ImageName",
                table: "PlayerEvents",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "IsMultiInstance",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "SubRoomId",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SupportMultiInstanceRoomChat",
                table: "PlayerEvents",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TagsCsv",
                table: "PlayerEvents",
                type: "TEXT",
                maxLength: 512,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "SavedImageType",
                table: "Photos",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "PlayerEventId",
                table: "Messages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Meta",
                table: "ClubAnnouncements",
                type: "TEXT",
                maxLength: 2000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "ChatMessages",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_PlayerEvents_ClubId",
                table: "PlayerEvents",
                column: "ClubId");

            migrationBuilder.CreateIndex(
                name: "IX_Cheers_OncePerTarget",
                table: "Cheers",
                columns: new[] { "FromPlayerId", "TargetPlayerId", "TargetRoomId", "TargetPhotoId", "TargetInventionId", "Type" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PlayerEvents_ClubId",
                table: "PlayerEvents");

            migrationBuilder.DropIndex(
                name: "IX_Cheers_OncePerTarget",
                table: "Cheers");

            migrationBuilder.DropColumn(
                name: "Accessibility",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "BroadcastingRoomInstanceId",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "CanRequestBroadcastPermissions",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "ClubId",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "DefaultBroadcastPermissions",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "ImageName",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "IsMultiInstance",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "SubRoomId",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "SupportMultiInstanceRoomChat",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "TagsCsv",
                table: "PlayerEvents");

            migrationBuilder.DropColumn(
                name: "SavedImageType",
                table: "Photos");

            migrationBuilder.DropColumn(
                name: "PlayerEventId",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "Meta",
                table: "ClubAnnouncements");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "ChatMessages");

            migrationBuilder.CreateIndex(
                name: "IX_Cheers_FromPlayerId_TargetPlayerId_TargetRoomId_TargetPhotoId_Type",
                table: "Cheers",
                columns: new[] { "FromPlayerId", "TargetPlayerId", "TargetRoomId", "TargetPhotoId", "Type" },
                unique: true);
        }
    }
}
