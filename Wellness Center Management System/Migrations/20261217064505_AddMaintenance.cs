using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wellness_Center_Management_System.Migrations
{
    /// <inheritdoc />
    public partial class AddMaintenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "EquipmentId",
                table: "MaintenanceTickets",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<DateTime>(
                name: "DateResolved",
                table: "MaintenanceTickets",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionNotes",
                table: "MaintenanceTickets",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TakenOutOfService",
                table: "MaintenanceTickets",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "EquipmentItems",
                columns: table => new
                {
                    EquipmentId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ClosesLocationWhenUnavailable = table.Column<bool>(type: "bit", nullable: false),
                    StatusChangedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentItems", x => x.EquipmentId);
                });

            migrationBuilder.CreateTable(
                name: "MaintenanceEvents",
                columns: table => new
                {
                    EventId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TicketId = table.Column<int>(type: "int", nullable: true),
                    EquipmentId = table.Column<int>(type: "int", nullable: true),
                    ActorId = table.Column<int>(type: "int", nullable: true),
                    ActorName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceEvents", x => x.EventId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceTickets_EquipmentId",
                table: "MaintenanceTickets",
                column: "EquipmentId");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceTickets_Status",
                table: "MaintenanceTickets",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentItems_Location",
                table: "EquipmentItems",
                column: "Location");

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceEvents_EquipmentId_Timestamp",
                table: "MaintenanceEvents",
                columns: new[] { "EquipmentId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceEvents_TicketId_Timestamp",
                table: "MaintenanceEvents",
                columns: new[] { "TicketId", "Timestamp" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EquipmentItems");

            migrationBuilder.DropTable(
                name: "MaintenanceEvents");

            migrationBuilder.DropIndex(
                name: "IX_MaintenanceTickets_EquipmentId",
                table: "MaintenanceTickets");

            migrationBuilder.DropIndex(
                name: "IX_MaintenanceTickets_Status",
                table: "MaintenanceTickets");

            migrationBuilder.DropColumn(
                name: "DateResolved",
                table: "MaintenanceTickets");

            migrationBuilder.DropColumn(
                name: "ResolutionNotes",
                table: "MaintenanceTickets");

            migrationBuilder.DropColumn(
                name: "TakenOutOfService",
                table: "MaintenanceTickets");

            migrationBuilder.AlterColumn<int>(
                name: "EquipmentId",
                table: "MaintenanceTickets",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
        }
    }
}
