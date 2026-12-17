using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wellness_Center_Management_System.Migrations
{
    /// <inheritdoc />
    public partial class AddPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAt",
                table: "PolicyConsents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PolicyDocumentId",
                table: "PolicyConsents",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SignatureName",
                table: "PolicyConsents",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SignedByUserId",
                table: "PolicyConsents",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PolicyDocuments",
                columns: table => new
                {
                    DocumentId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Version = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Audience = table.Column<int>(type: "int", nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Body = table.Column<string>(type: "nvarchar(max)", maxLength: 20000, nullable: false),
                    RequiredForParticipation = table.Column<bool>(type: "bit", nullable: false),
                    ValidMonths = table.Column<int>(type: "int", nullable: true),
                    RequiresReacceptance = table.Column<bool>(type: "bit", nullable: false),
                    ValidSignaturesFrom = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ChangeSummary = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<int>(type: "int", nullable: false),
                    CreatedByName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PublishedById = table.Column<int>(type: "int", nullable: true),
                    PublishedByName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    EndedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SupersededByDocumentId = table.Column<int>(type: "int", nullable: true),
                    RetiredReason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PolicyDocuments", x => x.DocumentId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PolicyConsents_MemberId_DocumentType",
                table: "PolicyConsents",
                columns: new[] { "MemberId", "DocumentType" });

            migrationBuilder.CreateIndex(
                name: "IX_PolicyConsents_PolicyDocumentId",
                table: "PolicyConsents",
                column: "PolicyDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_PolicyDocuments_DocumentType_Status",
                table: "PolicyDocuments",
                columns: new[] { "DocumentType", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PolicyDocuments_DocumentType_Version",
                table: "PolicyDocuments",
                columns: new[] { "DocumentType", "Version" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PolicyConsents_PolicyDocuments_PolicyDocumentId",
                table: "PolicyConsents",
                column: "PolicyDocumentId",
                principalTable: "PolicyDocuments",
                principalColumn: "DocumentId",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PolicyConsents_PolicyDocuments_PolicyDocumentId",
                table: "PolicyConsents");

            migrationBuilder.DropTable(
                name: "PolicyDocuments");

            migrationBuilder.DropIndex(
                name: "IX_PolicyConsents_MemberId_DocumentType",
                table: "PolicyConsents");

            migrationBuilder.DropIndex(
                name: "IX_PolicyConsents_PolicyDocumentId",
                table: "PolicyConsents");

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                table: "PolicyConsents");

            migrationBuilder.DropColumn(
                name: "PolicyDocumentId",
                table: "PolicyConsents");

            migrationBuilder.DropColumn(
                name: "SignatureName",
                table: "PolicyConsents");

            migrationBuilder.DropColumn(
                name: "SignedByUserId",
                table: "PolicyConsents");
        }
    }
}
