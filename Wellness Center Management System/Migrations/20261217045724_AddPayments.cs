using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wellness_Center_Management_System.Migrations
{
    /// <inheritdoc />
    public partial class AddPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AdjustedAmount",
                table: "BillingRecords",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTime>(
                name: "AlertAcknowledgedAt",
                table: "BillingRecords",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AlertAcknowledgedByStaffId",
                table: "BillingRecords",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BillingScheduleId",
                table: "BillingRecords",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CardBrand",
                table: "BillingRecords",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CardLast4",
                table: "BillingRecords",
                type: "nvarchar(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChargeType",
                table: "BillingRecords",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "BillingRecords",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FailureReason",
                table: "BillingRecords",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecordedByStaffId",
                table: "BillingRecords",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RefundedAmount",
                table: "BillingRecords",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "ReservationId",
                table: "BillingRecords",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "BillingRecords",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BillingAdjustments",
                columns: table => new
                {
                    AdjustmentId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TransactionId = table.Column<int>(type: "int", nullable: false),
                    MemberId = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RequestedById = table.Column<int>(type: "int", nullable: false),
                    RequestedByName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    RequestedByRole = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DecidedById = table.Column<int>(type: "int", nullable: true),
                    DecidedByName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    GatewayReference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingAdjustments", x => x.AdjustmentId);
                });

            migrationBuilder.CreateTable(
                name: "BillingSchedules",
                columns: table => new
                {
                    ScheduleId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MemberId = table.Column<int>(type: "int", nullable: false),
                    PlanId = table.Column<int>(type: "int", nullable: false),
                    Frequency = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    StartDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NextBillingDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    LastBilledAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastResult = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PaymentToken = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CardBrand = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    CardLast4 = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: true),
                    CreatedByStaffId = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingSchedules", x => x.ScheduleId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingRecords_MemberId_Timestamp",
                table: "BillingRecords",
                columns: new[] { "MemberId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_BillingRecords_PaymentStatus",
                table: "BillingRecords",
                column: "PaymentStatus");

            migrationBuilder.CreateIndex(
                name: "IX_BillingRecords_ReservationId",
                table: "BillingRecords",
                column: "ReservationId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingAdjustments_Status",
                table: "BillingAdjustments",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_BillingAdjustments_TransactionId",
                table: "BillingAdjustments",
                column: "TransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingSchedules_MemberId",
                table: "BillingSchedules",
                column: "MemberId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingSchedules_Status_NextBillingDate",
                table: "BillingSchedules",
                columns: new[] { "Status", "NextBillingDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillingAdjustments");

            migrationBuilder.DropTable(
                name: "BillingSchedules");

            migrationBuilder.DropIndex(
                name: "IX_BillingRecords_MemberId_Timestamp",
                table: "BillingRecords");

            migrationBuilder.DropIndex(
                name: "IX_BillingRecords_PaymentStatus",
                table: "BillingRecords");

            migrationBuilder.DropIndex(
                name: "IX_BillingRecords_ReservationId",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "AdjustedAmount",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "AlertAcknowledgedAt",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "AlertAcknowledgedByStaffId",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "BillingScheduleId",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "CardBrand",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "CardLast4",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "ChargeType",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "FailureReason",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "RecordedByStaffId",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "RefundedAmount",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "ReservationId",
                table: "BillingRecords");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "BillingRecords");
        }
    }
}
