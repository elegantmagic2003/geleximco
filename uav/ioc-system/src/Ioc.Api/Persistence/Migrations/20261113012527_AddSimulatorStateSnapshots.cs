using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ioc.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSimulatorStateSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dock_telemetry_snapshots",
                columns: table => new
                {
                    DockId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dock_telemetry_snapshots", x => x.DockId);
                    table.ForeignKey(
                        name: "FK_dock_telemetry_snapshots_docks_DockId",
                        column: x => x.DockId,
                        principalTable: "docks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vehicle_telemetry_snapshots",
                columns: table => new
                {
                    VehicleId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vehicle_telemetry_snapshots", x => x.VehicleId);
                    table.ForeignKey(
                        name: "FK_vehicle_telemetry_snapshots_vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dock_telemetry_snapshots");

            migrationBuilder.DropTable(
                name: "vehicle_telemetry_snapshots");
        }
    }
}
