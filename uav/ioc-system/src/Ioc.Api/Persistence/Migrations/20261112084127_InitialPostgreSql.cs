using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;

#nullable disable

namespace Ioc.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialPostgreSql : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:postgis", ",,");

            migrationBuilder.CreateTable(
                name: "docks",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Model = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    FirmwareVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PairedVehicleId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Location = table.Column<Point>(type: "geography (point, 4326)", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_docks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "mission_definitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    VehicleId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    HomeDockId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EstimatedDistanceMeters = table.Column<double>(type: "double precision", nullable: false),
                    EstimatedDurationSeconds = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mission_definitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "mission_executions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MissionDefinitionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MissionDefinitionVersion = table.Column<int>(type: "integer", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    VehicleId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    HomeDockId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CommandId = table.Column<Guid>(type: "uuid", nullable: true),
                    CurrentWaypointSequence = table.Column<int>(type: "integer", nullable: true),
                    ProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    FailureMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mission_executions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "traffic_alerts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Severity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Location = table.Column<Point>(type: "geography (point, 4326)", nullable: false),
                    RoadSegment = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Direction = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Lane = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    KilometerMarker = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SourceType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SourceId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    DetectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_traffic_alerts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "vehicle_commands",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    MissionExecutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vehicle_commands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "vehicles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Model = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    FirmwareVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    HomeDockId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vehicles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "mission_waypoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MissionDefinitionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Location = table.Column<Point>(type: "geography (point, 4326)", nullable: false),
                    AltitudeMeters = table.Column<double>(type: "double precision", nullable: false),
                    SpeedMetersPerSecond = table.Column<double>(type: "double precision", nullable: false),
                    HoldSeconds = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mission_waypoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_mission_waypoints_mission_definitions_MissionDefinitionId",
                        column: x => x.MissionDefinitionId,
                        principalTable: "mission_definitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mission_execution_waypoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MissionExecutionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Location = table.Column<Point>(type: "geography (point, 4326)", nullable: false),
                    AltitudeMeters = table.Column<double>(type: "double precision", nullable: false),
                    SpeedMetersPerSecond = table.Column<double>(type: "double precision", nullable: false),
                    HoldSeconds = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mission_execution_waypoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_mission_execution_waypoints_mission_executions_MissionExecu~",
                        column: x => x.MissionExecutionId,
                        principalTable: "mission_executions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_docks_Location",
                table: "docks",
                column: "Location")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "IX_docks_PairedVehicleId",
                table: "docks",
                column: "PairedVehicleId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_docks_SerialNumber",
                table: "docks",
                column: "SerialNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mission_definitions_VehicleId",
                table: "mission_definitions",
                column: "VehicleId",
                unique: true,
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_mission_execution_waypoints_Location",
                table: "mission_execution_waypoints",
                column: "Location")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "IX_mission_execution_waypoints_MissionExecutionId_Sequence",
                table: "mission_execution_waypoints",
                columns: new[] { "MissionExecutionId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mission_executions_VehicleId",
                table: "mission_executions",
                column: "VehicleId",
                unique: true,
                filter: "\"Status\" NOT IN ('Completed', 'Cancelled', 'Failed', 'Aborted')");

            migrationBuilder.CreateIndex(
                name: "IX_mission_waypoints_Location",
                table: "mission_waypoints",
                column: "Location")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "IX_mission_waypoints_MissionDefinitionId_Sequence",
                table: "mission_waypoints",
                columns: new[] { "MissionDefinitionId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_traffic_alerts_Code",
                table: "traffic_alerts",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_traffic_alerts_DetectedAt",
                table: "traffic_alerts",
                column: "DetectedAt");

            migrationBuilder.CreateIndex(
                name: "IX_traffic_alerts_Location",
                table: "traffic_alerts",
                column: "Location")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "IX_traffic_alerts_Status",
                table: "traffic_alerts",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_commands_CreatedAt",
                table: "vehicle_commands",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_commands_MissionExecutionId",
                table: "vehicle_commands",
                column: "MissionExecutionId");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_commands_VehicleId_Type_IdempotencyKey",
                table: "vehicle_commands",
                columns: new[] { "VehicleId", "Type", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_vehicles_HomeDockId",
                table: "vehicles",
                column: "HomeDockId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_vehicles_SerialNumber",
                table: "vehicles",
                column: "SerialNumber",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "docks");

            migrationBuilder.DropTable(
                name: "mission_execution_waypoints");

            migrationBuilder.DropTable(
                name: "mission_waypoints");

            migrationBuilder.DropTable(
                name: "traffic_alerts");

            migrationBuilder.DropTable(
                name: "vehicle_commands");

            migrationBuilder.DropTable(
                name: "vehicles");

            migrationBuilder.DropTable(
                name: "mission_executions");

            migrationBuilder.DropTable(
                name: "mission_definitions");
        }
    }
}
