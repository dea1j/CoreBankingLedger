using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreBankingLedger.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionAuditContext : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActorId",
                table: "Transactions",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrelationId",
                table: "Transactions",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_ActorId",
                table: "Transactions",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_CorrelationId",
                table: "Transactions",
                column: "CorrelationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Transactions_ActorId",
                table: "Transactions");

            migrationBuilder.DropIndex(
                name: "IX_Transactions_CorrelationId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ActorId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "Transactions");
        }
    }
}
