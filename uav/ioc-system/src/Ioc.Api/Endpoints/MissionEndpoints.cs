using Ioc.Api.Domain;
using Ioc.Api.Services;

namespace Ioc.Api.Endpoints;

public static class MissionEndpoints
{
    public static IEndpointRouteBuilder MapMissionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var missions = endpoints.MapGroup("/api/missions");

        missions.MapGet("/", (string? vehicleId, IMissionService service) =>
            Results.Ok(service.GetMissions(vehicleId)));
        missions.MapGet("/{missionId:guid}", (Guid missionId, IMissionService service) =>
            Results.Ok(EndpointResults.Require(
                service.GetMission(missionId), $"Mission '{missionId}' was not found.")));
        missions.MapPost("/validate", (SaveMissionDefinitionRequest request, IMissionService service) =>
            Results.Ok(service.Validate(request)));
        missions.MapPost("/", (SaveMissionDefinitionRequest request, IMissionService service) =>
        {
            var mission = service.Create(request);
            return Results.Created($"/api/missions/{mission.Id}", mission);
        });
        missions.MapPut("/{missionId:guid}", (
            Guid missionId,
            SaveMissionDefinitionRequest request,
            IMissionService service) => Results.Ok(service.Update(missionId, request)));
        missions.MapPost("/{missionId:guid}/set-active", (Guid missionId, IMissionService service) =>
            Results.Ok(service.SetActive(missionId)));

        var vehicles = endpoints.MapGroup("/api/vehicles/{vehicleId}");
        vehicles.MapGet("/active-mission", (string vehicleId, IMissionService service) =>
        {
            var mission = service.GetActiveMission(vehicleId);
            return mission is null ? Results.NoContent() : Results.Ok(mission);
        });
        vehicles.MapPost("/missions/preflight", async (
            string vehicleId,
            IMissionPreflightService preflight,
            CancellationToken cancellationToken) =>
            Results.Ok(await preflight.AssessActiveMissionAsync(vehicleId, cancellationToken)));

        return endpoints;
    }
}
