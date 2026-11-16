using Ioc.Api.Domain;
using Ioc.Api.Services;

namespace Ioc.Api.Endpoints;

public static class MissionExecutionEndpoints
{
    public static IEndpointRouteBuilder MapMissionExecutionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var executions = endpoints.MapGroup("/api/mission-executions");
        executions.MapGet("/", (string? vehicleId, IMissionExecutionService service) =>
            Results.Ok(service.GetExecutions(vehicleId)));
        executions.MapGet("/{executionId:guid}", (Guid executionId, IMissionExecutionService service) =>
            Results.Ok(EndpointResults.Require(
                service.GetExecution(executionId),
                $"Mission execution '{executionId}' was not found.")));

        var vehicles = endpoints.MapGroup("/api/vehicles/{vehicleId}");
        vehicles.MapGet("/active-mission-execution", (
            string vehicleId,
            IMissionExecutionService service) =>
        {
            var execution = service.GetActiveExecution(vehicleId);
            return execution is null ? Results.NoContent() : Results.Ok(execution);
        });
        vehicles.MapPost("/missions/start", StartMissionAsync);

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
            request.IdempotencyKey,
            cancellationToken);
        return Results.Accepted(
            $"/api/mission-executions/{result.Execution.Id}",
            result);
    }
}
