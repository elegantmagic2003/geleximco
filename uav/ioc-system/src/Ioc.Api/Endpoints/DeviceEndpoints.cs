using Ioc.Api.Domain;
using Ioc.Api.Services;

namespace Ioc.Api.Endpoints;

public static class DeviceEndpoints
{
    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api");
        var vehicles = api.MapGroup("/vehicles");
        var docks = api.MapGroup("/docks");

        vehicles.MapGet("/", (IUaGateway gateway) => Results.Ok(gateway.GetVehicles()));
        vehicles.MapGet("/{vehicleId}", (string vehicleId, IUaGateway gateway) =>
            Results.Ok(EndpointResults.Require(
                gateway.GetVehicle(vehicleId), $"Vehicle '{vehicleId}' was not found.")));
        vehicles.MapGet("/{vehicleId}/telemetry", (string vehicleId, IUaGateway gateway) =>
            Results.Ok(EndpointResults.Require(
                gateway.GetTelemetry(vehicleId), $"Telemetry for Vehicle '{vehicleId}' was not found.")));
        vehicles.MapGet("/{vehicleId}/video-session", GetVideoSessionAsync);
        vehicles.MapGet("/{vehicleId}/commands/available", (string vehicleId, IUaGateway gateway) =>
            Results.Ok(gateway.GetAvailableCommands(vehicleId)));
        vehicles.MapPost("/{vehicleId}/commands", SendCommandAsync);

        docks.MapGet("/", (IUaGateway gateway) => Results.Ok(gateway.GetDocks()));
        docks.MapGet("/{dockId}", (string dockId, IUaGateway gateway) =>
            Results.Ok(EndpointResults.Require(
                gateway.GetDock(dockId), $"Dock '{dockId}' was not found.")));
        docks.MapGet("/{dockId}/telemetry", (string dockId, IUaGateway gateway) =>
            Results.Ok(EndpointResults.Require(
                gateway.GetDockTelemetry(dockId), $"Telemetry for Dock '{dockId}' was not found.")));

        api.MapGet("/commands", (string? vehicleId, IUaGateway gateway) =>
            Results.Ok(gateway.GetCommands(vehicleId)));

        return endpoints;
    }

    private static async Task<IResult> GetVideoSessionAsync(
        string vehicleId,
        IMediaStreamService mediaStreams,
        CancellationToken cancellationToken)
    {
        var session = await mediaStreams.GetSessionAsync(vehicleId, cancellationToken);
        return session is null ? Results.NotFound() : Results.Ok(session);
    }

    private static async Task<IResult> SendCommandAsync(
        string vehicleId,
        CreateCommandRequest request,
        IUaGateway gateway,
        CancellationToken cancellationToken)
    {
        var command = await gateway.SendCommandAsync(
            vehicleId,
            request.Type,
            request.IdempotencyKey,
            cancellationToken);
        return Results.Accepted($"/api/commands/{command.Id}", command);
    }
}
