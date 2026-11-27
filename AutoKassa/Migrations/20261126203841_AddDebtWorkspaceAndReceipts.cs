using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoKassa.Migrations
{
    /// <inheritdoc />
    public partial class AddDebtWorkspaceAndReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DebtDueDate",
                table: "Transactions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AuthorityBasis",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FullName",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Inn",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsOrganization",
                table: "Counterparties",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Ogrn",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PassportDivisionCode",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PassportIssueDate",
                table: "Counterparties",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PassportIssuedBy",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PassportSeriesNumber",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Representative",
                table: "Counterparties",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DebtReceipts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DebtTransactionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Template = table.Column<string>(type: "TEXT", nullable: false),
                    DebtorName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    CreditorName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    DebtorDetails = table.Column<string>(type: "TEXT", nullable: true),
                    CreditorDetails = table.Column<string>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    City = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    DebtorSignatory = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CreditorSignatory = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DebtReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DebtReceipts_Transactions_DebtTransactionId",
                        column: x => x.DebtTransactionId,
                        principalTable: "Transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrganizationProfiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    LegalName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    Inn = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    Ogrn = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    Address = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    City = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Phone = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    Signatory = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    AuthorityBasis = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationProfiles", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "OrganizationProfiles",
                columns: new[] { "Id", "Address", "AuthorityBasis", "City", "Inn", "LegalName", "Name", "Ogrn", "Phone", "Signatory" },
                values: new object[] { 1, null, null, null, null, null, null, null, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_DebtReceipt_DebtTransactionId",
                table: "DebtReceipts",
                column: "DebtTransactionId",
                unique: true);

            migrationBuilder.Sql("""
                INSERT INTO "TransactionsFts" (rowid, "Description")
                SELECT t."Id", t."Description"
                FROM "Transactions" t
                WHERE t."Description" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM "TransactionsFts" f WHERE f.rowid = t."Id");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DebtReceipts");

            migrationBuilder.DropTable(
                name: "OrganizationProfiles");

            migrationBuilder.DropColumn(
                name: "DebtDueDate",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "AuthorityBasis",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "FullName",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "Inn",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "IsOrganization",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "Ogrn",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "PassportDivisionCode",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "PassportIssueDate",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "PassportIssuedBy",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "PassportSeriesNumber",
                table: "Counterparties");

            migrationBuilder.DropColumn(
                name: "Representative",
                table: "Counterparties");
        }
    }
}
