using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wellness_Center_Management_System.Migrations
{
    /// <inheritdoc />
    public partial class AddGuestDayPass : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GuestDayPasses",
                columns: table => new
                {
                    GuestDayPassId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GuestName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    Phone = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    VisitDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PassCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    PassStatus = table.Column<int>(type: "int", nullable: false),
                    WaiverSigned = table.Column<bool>(type: "bit", nullable: false),
                    WaiverDocumentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    WaiverVersion = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    WaiverSignedTimestamp = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DigitalSignatureToken = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    PaymentStatus = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GuestDayPasses", x => x.GuestDayPassId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GuestDayPasses");
        }
    }
}
