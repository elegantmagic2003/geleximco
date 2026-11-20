using Ioc.Api.Domain;
using Ioc.Api.Services;
using Ioc.Api.Security;

namespace Ioc.Api.Endpoints;

public static class MissionEndpoints
{
    public static IEndpointRouteBuilder MapMissionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var missions = endpoints.MapGroup("/api/missions").RequireAuthorization(Permissions.MissionsRead);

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
        }).RequireAuthorization(Permissions.MissionsWrite);
        missions.MapPut("/{missionId:guid}", (
            Guid missionId,
            SaveMissionDefinitionRequest request,
            IMissionService service) => Results.Ok(service.Update(missionId, request))).RequireAuthorization(Permissions.MissionsWrite);
        missions.MapDelete("/{missionId:guid}", (Guid missionId, IMissionService service) =>
        {
            service.Delete(missionId);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.MissionsDelete);
        missions.MapPost("/{missionId:guid}/set-active", (Guid missionId, IMissionService service) =>
            Results.Ok(service.SetActive(missionId))).RequireAuthorization(Permissions.MissionsAssign);
        missions.MapPost("/{missionId:guid}/unset-active", (Guid missionId, IMissionService service) =>
            Results.Ok(service.UnsetActive(missionId))).RequireAuthorization(Permissions.MissionsAssign);

        var vehicles = endpoints.MapGroup("/api/vehicles/{vehicleId}");
        vehicles.MapGet("/active-mission", (string vehicleId, IMissionService service) =>
        {
            var mission = service.GetActiveMission(vehicleId);
            return mission is null ? Results.NoContent() : Results.Ok(mission);
        }).RequireAuthorization(Permissions.MissionsRead);
        vehicles.MapPost("/missions/preflight", async (
            string vehicleId,
            IMissionPreflightService preflight,
            CancellationToken cancellationToken) =>
            Results.Ok(await preflight.AssessActiveMissionAsync(vehicleId, cancellationToken))).RequireAuthorization(Permissions.MissionsPreflight);

        return endpoints;
    }
}
