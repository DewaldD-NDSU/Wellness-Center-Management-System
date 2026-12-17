using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wellness_Center_Management_System.Migrations
{
    /// <inheritdoc />
    public partial class AddFacilityCheckIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "KeyFobId",
                table: "Users",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAt",
                table: "GuestDayPasses",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "DateOfBirth",
                table: "GuestDayPasses",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MemberId",
                table: "GuestDayPasses",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "GuestDayPassId",
                table: "BillingRecords",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FacilityCheckIns",
                columns: table => new
                {
                    FacilityCheckInId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Credential = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Granted = table.Column<bool>(type: "bit", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: true),
                    GuestDayPassId = table.Column<int>(type: "int", nullable: true),
                    CredentialHint = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    DenialReason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    StaffId = table.Column<int>(type: "int", nullable: true),
                    Station = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FacilityCheckIns", x => x.FacilityCheckInId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Users_KeyFobId",
                table: "Users",
                column: "KeyFobId",
                unique: true,
                filter: "[KeyFobId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GuestDayPasses_MemberId",
                table: "GuestDayPasses",
                column: "MemberId");

            migrationBuilder.CreateIndex(
                name: "IX_GuestDayPasses_PassCode",
                table: "GuestDayPasses",
                column: "PassCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GuestDayPasses_VisitDate_PassStatus",
                table: "GuestDayPasses",
                columns: new[] { "VisitDate", "PassStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_BillingRecords_GuestDayPassId",
                table: "BillingRecords",
                column: "GuestDayPassId");

            migrationBuilder.CreateIndex(
                name: "IX_FacilityCheckIns_GuestDayPassId_Timestamp",
                table: "FacilityCheckIns",
                columns: new[] { "GuestDayPassId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_FacilityCheckIns_Timestamp",
                table: "FacilityCheckIns",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_FacilityCheckIns_UserId_Timestamp",
                table: "FacilityCheckIns",
                columns: new[] { "UserId", "Timestamp" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FacilityCheckIns");

            migrationBuilder.DropIndex(
                name: "IX_Users_KeyFobId",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_GuestDayPasses_MemberId",
                table: "GuestDayPasses");

            migrationBuilder.DropIndex(
                name: "IX_GuestDayPasses_PassCode",
                table: "GuestDayPasses");

            migrationBuilder.DropIndex(
                name: "IX_GuestDayPasses_VisitDate_PassStatus",
                table: "GuestDayPasses");

            migrationBuilder.DropIndex(
                name: "IX_BillingRecords_GuestDayPassId",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "KeyFobId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "GuestDayPasses");

            migrationBuilder.DropColumn(
                name: "DateOfBirth",
                table: "GuestDayPasses");

            migrationBuilder.DropColumn(
                name: "MemberId",
                table: "GuestDayPasses");

            migrationBuilder.DropColumn(
                name: "GuestDayPassId",
                table: "BillingRecords");
        }
    }
}
