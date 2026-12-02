using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ticketing_platform.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveBookingPaymentReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "payment_reference",
                table: "bookings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "payment_reference",
                table: "bookings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }
    }
}
