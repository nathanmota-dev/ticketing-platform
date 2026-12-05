using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ticketing_platform.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEventFlyer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "flyer_key",
                table: "events",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_events_flyer_key",
                table: "events",
                column: "flyer_key",
                unique: true,
                filter: "flyer_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_events_flyer_key",
                table: "events");

            migrationBuilder.DropColumn(
                name: "flyer_key",
                table: "events");
        }
    }
}
