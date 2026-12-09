using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CampusConnect.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyTripEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DailyTripEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    UserId = table.Column<string>(type: "varchar(255)", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TripDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    AddedAfterOutboundCutoff = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ConfirmedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    OutboundChecked = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    OutboundCheckedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ReturnChecked = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ReturnCheckedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyTripEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DailyTripEntries_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "DailyTrips",
                columns: table => new
                {
                    TripDate = table.Column<DateOnly>(type: "date", nullable: false),
                    VehicleType = table.Column<int>(type: "int", nullable: false),
                    SeatCapacity = table.Column<int>(type: "int", nullable: false),
                    IsManualOverride = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    LockedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedByUserId = table.Column<string>(type: "varchar(255)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyTrips", x => x.TripDate);
                    table.ForeignKey(
                        name: "FK_DailyTrips_AspNetUsers_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_DailyTripEntries_TripDate",
                table: "DailyTripEntries",
                column: "TripDate");

            migrationBuilder.CreateIndex(
                name: "UX_DailyTripEntries_UserId_TripDate",
                table: "DailyTripEntries",
                columns: new[] { "UserId", "TripDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DailyTrips_UpdatedByUserId",
                table: "DailyTrips",
                column: "UpdatedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DailyTripEntries");

            migrationBuilder.DropTable(
                name: "DailyTrips");
        }
    }
}
