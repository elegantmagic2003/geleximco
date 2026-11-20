using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;

#nullable disable

namespace Ioc.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PersistBuildingDataset : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "building_dataset_tiles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    Bounds = table.Column<Polygon>(type: "geometry (polygon, 4326)", nullable: false),
                    SourceXml = table.Column<string>(type: "text", nullable: true),
                    SyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AttemptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_building_dataset_tiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "stored_buildings",
                columns: table => new
                {
                    TileId = table.Column<string>(type: "text", nullable: false),
                    OsmId = table.Column<string>(type: "text", nullable: false),
                    Footprint = table.Column<Geometry>(type: "geometry (geometry, 4326)", nullable: false),
                    HeightMeters = table.Column<double>(type: "double precision", nullable: false),
                    HeightEstimated = table.Column<bool>(type: "boolean", nullable: false),
                    GroundEllipsoidHeightMeters = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stored_buildings", x => new { x.TileId, x.OsmId });
                    table.ForeignKey(
                        name: "FK_stored_buildings_building_dataset_tiles_TileId",
                        column: x => x.TileId,
                        principalTable: "building_dataset_tiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_building_dataset_tiles_Bounds",
                table: "building_dataset_tiles",
                column: "Bounds")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "IX_stored_buildings_Footprint",
                table: "stored_buildings",
                column: "Footprint")
                .Annotation("Npgsql:IndexMethod", "gist");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stored_buildings");

            migrationBuilder.DropTable(
                name: "building_dataset_tiles");
        }
    }
}
