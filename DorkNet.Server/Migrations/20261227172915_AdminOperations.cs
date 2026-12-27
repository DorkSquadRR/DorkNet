using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DorkNet.Server.Migrations
{
    /// <inheritdoc />
    public partial class AdminOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlayerActivity",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    RefId = table.Column<long>(type: "INTEGER", nullable: false),
                    InstanceId = table.Column<long>(type: "INTEGER", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", nullable: false),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerActivity", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlayerNotes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    AdminPlayerId = table.Column<long>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerNotes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequestFailures",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Route = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    PlayerId = table.Column<long>(type: "INTEGER", nullable: true),
                    Error = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestFailures", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequestMetrics",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Route = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Count = table.Column<int>(type: "INTEGER", nullable: false),
                    Failed = table.Column<int>(type: "INTEGER", nullable: false),
                    Refused = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms10 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms25 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms50 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms75 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms100 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms150 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms250 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms500 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms1000 = table.Column<int>(type: "INTEGER", nullable: false),
                    Ms2500 = table.Column<int>(type: "INTEGER", nullable: false),
                    MsOver = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestMetrics", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ServerSamples",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PlayersOnline = table.Column<int>(type: "INTEGER", nullable: false),
                    RoomsOpen = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerSamples", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerActivity_At",
                table: "PlayerActivity",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerActivity_InstanceId",
                table: "PlayerActivity",
                column: "InstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerActivity_PlayerId_At",
                table: "PlayerActivity",
                columns: new[] { "PlayerId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerNotes_PlayerId",
                table: "PlayerNotes",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_RequestFailures_At",
                table: "RequestFailures",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_RequestFailures_Route_At",
                table: "RequestFailures",
                columns: new[] { "Route", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_RequestMetrics_At",
                table: "RequestMetrics",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_ServerSamples_At",
                table: "ServerSamples",
                column: "At",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlayerActivity");

            migrationBuilder.DropTable(
                name: "PlayerNotes");

            migrationBuilder.DropTable(
                name: "RequestFailures");

            migrationBuilder.DropTable(
                name: "RequestMetrics");

            migrationBuilder.DropTable(
                name: "ServerSamples");
        }
    }
}
