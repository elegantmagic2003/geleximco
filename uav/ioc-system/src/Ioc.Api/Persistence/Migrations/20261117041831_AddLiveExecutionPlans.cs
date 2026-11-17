using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ioc.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLiveExecutionPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LivePlanJson",
                table: "mission_executions",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LivePlanJson",
                table: "mission_executions");
        }
    }
}
