using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ioc.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DefaultAbsoluteEllipsoidAltitude : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "AltitudeReference",
                table: "mission_waypoints",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Wgs84Ellipsoid",
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32);

            migrationBuilder.AlterColumn<string>(
                name: "AltitudeReference",
                table: "mission_execution_waypoints",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Wgs84Ellipsoid",
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "AltitudeReference",
                table: "mission_waypoints",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldDefaultValue: "Wgs84Ellipsoid");

            migrationBuilder.AlterColumn<string>(
                name: "AltitudeReference",
                table: "mission_execution_waypoints",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldDefaultValue: "Wgs84Ellipsoid");
        }
    }
}
