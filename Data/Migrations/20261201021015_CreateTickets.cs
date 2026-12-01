using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ticketing_platform.Data.Migrations
{
    /// <inheritdoc />
    public partial class CreateTickets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ticket_batches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    price = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_batches", x => x.id);
                    table.ForeignKey(
                        name: "fk_ticket_batches_events_event_id",
                        column: x => x.event_id,
                        principalTable: "events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_ticket_batches_venue_sections_section_id",
                        column: x => x.section_id,
                        principalTable: "venue_sections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tickets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seat_id = table.Column<Guid>(type: "uuid", nullable: true),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tickets", x => x.id);
                    table.ForeignKey(
                        name: "fk_tickets_events_event_id",
                        column: x => x.event_id,
                        principalTable: "events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tickets_seats_seat_id",
                        column: x => x.seat_id,
                        principalTable: "seats",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tickets_ticket_batches_batch_id",
                        column: x => x.batch_id,
                        principalTable: "ticket_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tickets_venue_sections_section_id",
                        column: x => x.section_id,
                        principalTable: "venue_sections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_batches_event_id_section_id_number",
                table: "ticket_batches",
                columns: new[] { "event_id", "section_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ticket_batches_section_id",
                table: "ticket_batches",
                column: "section_id");

            migrationBuilder.CreateIndex(
                name: "ix_tickets_batch_id",
                table: "tickets",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_tickets_event_id_seat_id",
                table: "tickets",
                columns: new[] { "event_id", "seat_id" },
                unique: true,
                filter: "seat_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_tickets_event_id_section_id_status",
                table: "tickets",
                columns: new[] { "event_id", "section_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_tickets_seat_id",
                table: "tickets",
                column: "seat_id");

            migrationBuilder.CreateIndex(
                name: "ix_tickets_section_id",
                table: "tickets",
                column: "section_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tickets");

            migrationBuilder.DropTable(
                name: "ticket_batches");
        }
    }
}
