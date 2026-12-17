using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wellness_Center_Management_System.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "StaffSchedules",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ShiftEnd",
                table: "StaffSchedules",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "ShiftStart",
                table: "StaffSchedules",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "CancellationReason",
                table: "ProgramSessions",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "ProgramSessions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCancelled",
                table: "ProgramSessions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "RoleRequirements",
                columns: table => new
                {
                    RequirementId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Role = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Certification = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleRequirements", x => x.RequirementId);
                });

            migrationBuilder.CreateTable(
                name: "StaffCertifications",
                columns: table => new
                {
                    CertificationId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StaffId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IssuedOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ExpiresOn = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaffCertifications", x => x.CertificationId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StaffSchedules_ShiftStart",
                table: "StaffSchedules",
                column: "ShiftStart");

            migrationBuilder.CreateIndex(
                name: "IX_StaffSchedules_StaffId_ShiftStart",
                table: "StaffSchedules",
                columns: new[] { "StaffId", "ShiftStart" });

            migrationBuilder.CreateIndex(
                name: "IX_ProgramSessions_InstructorId_StartTime",
                table: "ProgramSessions",
                columns: new[] { "InstructorId", "StartTime" });

            migrationBuilder.CreateIndex(
                name: "IX_ProgramSessions_StartTime",
                table: "ProgramSessions",
                column: "StartTime");

            migrationBuilder.CreateIndex(
                name: "IX_RoleRequirements_Role_Certification",
                table: "RoleRequirements",
                columns: new[] { "Role", "Certification" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StaffCertifications_StaffId_Name",
                table: "StaffCertifications",
                columns: new[] { "StaffId", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RoleRequirements");

            migrationBuilder.DropTable(
                name: "StaffCertifications");

            migrationBuilder.DropIndex(
                name: "IX_StaffSchedules_ShiftStart",
                table: "StaffSchedules");

            migrationBuilder.DropIndex(
                name: "IX_StaffSchedules_StaffId_ShiftStart",
                table: "StaffSchedules");

            migrationBuilder.DropIndex(
                name: "IX_ProgramSessions_InstructorId_StartTime",
                table: "ProgramSessions");

            migrationBuilder.DropIndex(
                name: "IX_ProgramSessions_StartTime",
                table: "ProgramSessions");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "StaffSchedules");

            migrationBuilder.DropColumn(
                name: "ShiftEnd",
                table: "StaffSchedules");

            migrationBuilder.DropColumn(
                name: "ShiftStart",
                table: "StaffSchedules");

            migrationBuilder.DropColumn(
                name: "CancellationReason",
                table: "ProgramSessions");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "ProgramSessions");

            migrationBuilder.DropColumn(
                name: "IsCancelled",
                table: "ProgramSessions");
        }
    }
}
