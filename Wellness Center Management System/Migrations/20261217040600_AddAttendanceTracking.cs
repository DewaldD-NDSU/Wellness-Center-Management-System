using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wellness_Center_Management_System.Migrations
{
    /// <inheritdoc />
    public partial class AddAttendanceTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsUnregistered",
                table: "AttendanceLogs",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "RecordedByStaffId",
                table: "AttendanceLogs",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceLogs_ParticipantId_CheckInTimestamp",
                table: "AttendanceLogs",
                columns: new[] { "ParticipantId", "CheckInTimestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceLogs_SessionId_ParticipantId",
                table: "AttendanceLogs",
                columns: new[] { "SessionId", "ParticipantId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttendanceLogs_ParticipantId_CheckInTimestamp",
                table: "AttendanceLogs");

            migrationBuilder.DropIndex(
                name: "IX_AttendanceLogs_SessionId_ParticipantId",
                table: "AttendanceLogs");

            migrationBuilder.DropColumn(
                name: "IsUnregistered",
                table: "AttendanceLogs");

            migrationBuilder.DropColumn(
                name: "RecordedByStaffId",
                table: "AttendanceLogs");
        }
    }
}
