using Ioc.Api.Domain;
using Ioc.Api.Services;
using Ioc.Api.Security;

namespace Ioc.Api.Endpoints;

public static class MissionExecutionEndpoints
{
    public static IEndpointRouteBuilder MapMissionExecutionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var executions = endpoints.MapGroup("/api/mission-executions").RequireAuthorization(Permissions.ExecutionsRead);
        executions.MapGet("/", (string? vehicleId, IMissionExecutionService service, IUaGateway gateway) =>
            Results.Ok(service.GetExecutions(vehicleId).Select(execution =>
                execution.Status is MissionExecutionStatus.Executing or MissionExecutionStatus.Paused
                    ? execution with { LivePlan = gateway.GetExecutionPlan(execution.Id) }
                    : execution)));
        executions.MapGet("/{executionId:guid}", (Guid executionId, IMissionExecutionService service, IUaGateway gateway) =>
        {
            var execution = EndpointResults.Require(service.GetExecution(executionId), $"Mission execution '{executionId}' was not found.");
            return Results.Ok(execution with { LivePlan = gateway.GetExecutionPlan(executionId) });
        });
        executions.MapPut("/{executionId:guid}/route", async (Guid executionId, AmendExecutionRequest request,
            IUaGateway gateway, CancellationToken cancellationToken) =>
            Results.Ok(await gateway.AmendExecutionAsync(executionId, request, cancellationToken))).RequireAuthorization(Permissions.ExecutionsAmend);

        var vehicles = endpoints.MapGroup("/api/vehicles/{vehicleId}");
        vehicles.MapGet("/active-mission-execution", (
            string vehicleId,
            IMissionExecutionService service, IUaGateway gateway) =>
        {
            var execution = service.GetActiveExecution(vehicleId);
            return execution is null ? Results.NoContent() : Results.Ok(execution with { LivePlan = gateway.GetExecutionPlan(execution.Id) });
        }).RequireAuthorization(Permissions.ExecutionsRead);
        vehicles.MapPost("/missions/start", StartMissionAsync).RequireAuthorization(Permissions.MissionsStart, Permissions.MissionsPreflight);

        return endpoints;
    }

    private static async Task<IResult> StartMissionAsync(
        string vehicleId,
        StartMissionRequest request,
        IMissionStartService missionStarts,
        CancellationToken cancellationToken)
    {
        var result = await missionStarts.StartAsync(
            vehicleId,
            request,
            cancellationToken);
        return Results.Accepted(
            $"/api/mission-executions/{result.Execution.Id}",
            result);
    }
}
