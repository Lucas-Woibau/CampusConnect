using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CampusConnect.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyRouteRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DailyRouteRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    TripDate = table.Column<DateOnly>(type: "date", nullable: false),
                    RouteName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DriverUserId = table.Column<string>(type: "varchar(255)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CurrentStopIndex = table.Column<int>(type: "int", nullable: false, defaultValue: -1),
                    ClaimedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastUpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyRouteRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DailyRouteRuns_AspNetUsers_DriverUserId",
                        column: x => x.DriverUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "DailyRouteStopEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    DailyRouteRunId = table.Column<int>(type: "int", nullable: false),
                    StopIndex = table.Column<int>(type: "int", nullable: false),
                    StopName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DepartedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    MarkedByUserId = table.Column<string>(type: "varchar(255)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyRouteStopEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DailyRouteStopEvents_AspNetUsers_MarkedByUserId",
                        column: x => x.MarkedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_DailyRouteStopEvents_DailyRouteRuns_DailyRouteRunId",
                        column: x => x.DailyRouteRunId,
                        principalTable: "DailyRouteRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_DailyRouteRuns_DriverUserId",
                table: "DailyRouteRuns",
                column: "DriverUserId");

            migrationBuilder.CreateIndex(
                name: "IX_DailyRouteRuns_TripDate_DriverUserId",
                table: "DailyRouteRuns",
                columns: new[] { "TripDate", "DriverUserId" });

            migrationBuilder.CreateIndex(
                name: "UX_DailyRouteRuns_TripDate_RouteName",
                table: "DailyRouteRuns",
                columns: new[] { "TripDate", "RouteName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DailyRouteStopEvents_MarkedByUserId",
                table: "DailyRouteStopEvents",
                column: "MarkedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_DailyRouteStopEvents_Run_StopIndex",
                table: "DailyRouteStopEvents",
                columns: new[] { "DailyRouteRunId", "StopIndex" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DailyRouteStopEvents");

            migrationBuilder.DropTable(
                name: "DailyRouteRuns");
        }
    }
}
