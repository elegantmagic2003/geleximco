using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ioc.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StandardizeAltitudeFor3d : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AltitudeReference",
                table: "mission_waypoints",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "RelativeToHome");

            migrationBuilder.AddColumn<string>(
                name: "AltitudeReference",
                table: "mission_execution_waypoints",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "RelativeToHome");

            migrationBuilder.AddColumn<double>(
                name: "EllipsoidHeightMeters",
                table: "docks",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AltitudeReference",
                table: "mission_waypoints");

            migrationBuilder.DropColumn(
                name: "AltitudeReference",
                table: "mission_execution_waypoints");

            migrationBuilder.DropColumn(
                name: "EllipsoidHeightMeters",
                table: "docks");
        }
    }
}
