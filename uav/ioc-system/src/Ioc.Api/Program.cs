using System.Text.Json.Serialization;
using Ioc.Api.Domain;
using Ioc.Api.Hubs;
using Ioc.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
});

builder.Services.AddSingleton<IMissionExecutionService, InMemoryMissionExecutionService>();
builder.Services.AddSingleton<ITrafficAlertService, InMemoryTrafficAlertService>();
builder.Services.AddSingleton<SimulatedUaGateway>();
builder.Services.AddSingleton<IUaGateway>(provider => provider.GetRequiredService<SimulatedUaGateway>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<SimulatedUaGateway>());
builder.Services.AddSingleton<IMissionService, InMemoryMissionService>();
builder.Services.Configure<MediaGatewayOptions>(
    builder.Configuration.GetSection(MediaGatewayOptions.SectionName));
builder.Services.AddHttpClient<IMediaStreamService, MediaMtxStreamService>();

var app = builder.Build();

app.UseCors();

app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    adapter = "simulator",
    timestamp = DateTimeOffset.UtcNow
}));

app.MapGet("/api/vehicles", (IUaGateway gateway) => Results.Ok(gateway.GetVehicles()));

app.MapGet("/api/vehicles/{vehicleId}", (string vehicleId, IUaGateway gateway) =>
{
    var vehicle = gateway.GetVehicle(vehicleId);
    return vehicle is null ? Results.NotFound() : Results.Ok(vehicle);
});

app.MapGet("/api/docks", (IUaGateway gateway) => Results.Ok(gateway.GetDocks()));

app.MapGet("/api/docks/{dockId}", (string dockId, IUaGateway gateway) =>
{
    var dock = gateway.GetDock(dockId);
    return dock is null ? Results.NotFound() : Results.Ok(dock);
});

app.MapGet("/api/docks/{dockId}/telemetry", (string dockId, IUaGateway gateway) =>
{
    var telemetry = gateway.GetDockTelemetry(dockId);
    return telemetry is null ? Results.NotFound() : Results.Ok(telemetry);
});

app.MapGet("/api/vehicles/{vehicleId}/telemetry", (string vehicleId, IUaGateway gateway) =>
{
    var telemetry = gateway.GetTelemetry(vehicleId);
    return telemetry is null ? Results.NotFound() : Results.Ok(telemetry);
});

app.MapGet("/api/vehicles/{vehicleId}/video-session", async (
    string vehicleId,
    IMediaStreamService mediaStreams,
    CancellationToken cancellationToken) =>
{
    var session = await mediaStreams.GetSessionAsync(vehicleId, cancellationToken);
    return session is null ? Results.NotFound() : Results.Ok(session);
});

app.MapGet("/api/vehicles/{vehicleId}/commands/available", (string vehicleId, IUaGateway gateway) =>
{
    try
    {
        return Results.Ok(gateway.GetAvailableCommands(vehicleId));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
});

app.MapGet("/api/commands", (string? vehicleId, IUaGateway gateway) =>
    Results.Ok(gateway.GetCommands(vehicleId)));

app.MapGet("/api/traffic-alerts", (
    TrafficAlertStatus? status,
    TrafficAlertType? type,
    AlertSeverity? severity,
    ITrafficAlertService alerts) =>
    Results.Ok(alerts.GetAlerts(status, type, severity)));

app.MapGet("/api/traffic-alerts/{alertId:guid}", (
    Guid alertId,
    ITrafficAlertService alerts) =>
{
    var alert = alerts.GetAlert(alertId);
    return alert is null ? Results.NotFound() : Results.Ok(alert);
});

app.MapPost("/api/traffic-alerts", (
    SaveTrafficAlertRequest request,
    ITrafficAlertService alerts) =>
{
    try
    {
        var alert = alerts.Create(request);
        return Results.Created($"/api/traffic-alerts/{alert.Id}", alert);
    }
    catch (TrafficAlertValidationException exception)
    {
        return Results.BadRequest(new { errors = exception.Errors });
    }
});

app.MapPut("/api/traffic-alerts/{alertId:guid}", (
    Guid alertId,
    SaveTrafficAlertRequest request,
    ITrafficAlertService alerts) =>
{
    try
    {
        return Results.Ok(alerts.Update(alertId, request));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (TrafficAlertValidationException exception)
    {
        return Results.BadRequest(new { errors = exception.Errors });
    }
});

app.MapPatch("/api/traffic-alerts/{alertId:guid}/status", (
    Guid alertId,
    ChangeTrafficAlertStatusRequest request,
    ITrafficAlertService alerts) =>
{
    try
    {
        return Results.Ok(alerts.ChangeStatus(alertId, request.Status));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
});

app.MapGet("/api/missions", (string? vehicleId, IMissionService missions) =>
    Results.Ok(missions.GetMissions(vehicleId)));

app.MapGet("/api/missions/{missionId:guid}", (Guid missionId, IMissionService missions) =>
{
    var mission = missions.GetMission(missionId);
    return mission is null ? Results.NotFound() : Results.Ok(mission);
});

app.MapGet("/api/vehicles/{vehicleId}/active-mission", (string vehicleId, IMissionService missions) =>
{
    var mission = missions.GetActiveMission(vehicleId);
    return mission is null ? Results.NoContent() : Results.Ok(mission);
});

app.MapPost("/api/missions/validate", (SaveMissionDefinitionRequest request, IMissionService missions) =>
    Results.Ok(missions.Validate(request)));

app.MapPost("/api/missions", (SaveMissionDefinitionRequest request, IMissionService missions) =>
{
    try
    {
        var mission = missions.Create(request);
        return Results.Created($"/api/missions/{mission.Id}", mission);
    }
    catch (MissionValidationException exception)
    {
        return Results.BadRequest(new { errors = exception.Errors });
    }
});

app.MapPut("/api/missions/{missionId:guid}", (Guid missionId, SaveMissionDefinitionRequest request, IMissionService missions) =>
{
    try
    {
        return Results.Ok(missions.Update(missionId, request));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (MissionValidationException exception)
    {
        return Results.BadRequest(new { errors = exception.Errors });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
});

app.MapPost("/api/missions/{missionId:guid}/set-active", (Guid missionId, IMissionService missions) =>
{
    try
    {
        return Results.Ok(missions.SetActive(missionId));
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (MissionValidationException exception)
    {
        return Results.BadRequest(new { errors = exception.Errors });
    }
});

app.MapGet("/api/mission-executions", (string? vehicleId, IMissionExecutionService executions) =>
    Results.Ok(executions.GetExecutions(vehicleId)));

app.MapGet("/api/mission-executions/{executionId:guid}", (
    Guid executionId,
    IMissionExecutionService executions) =>
{
    var execution = executions.GetExecution(executionId);
    return execution is null ? Results.NotFound() : Results.Ok(execution);
});

app.MapGet("/api/vehicles/{vehicleId}/active-mission-execution", (
    string vehicleId,
    IMissionExecutionService executions) =>
{
    var execution = executions.GetActiveExecution(vehicleId);
    return execution is null ? Results.NoContent() : Results.Ok(execution);
});

app.MapPost("/api/vehicles/{vehicleId}/missions/start", async (
    string vehicleId,
    StartMissionRequest request,
    IMissionService missions,
    IMissionExecutionService executions,
    IUaGateway gateway,
    CancellationToken cancellationToken) =>
{
    var mission = missions.GetActiveMission(vehicleId);
    if (mission is null)
    {
        return Results.BadRequest(new { error = $"Vehicle '{vehicleId}' has no active mission definition." });
    }

    MissionExecution? execution = null;
    try
    {
        execution = executions.Create(mission);
        executions.UpdateProgress(execution.Id, MissionExecutionStatus.Uploading);
        var command = await gateway.StartMissionAsync(
            mission,
            execution.Id,
            request.IdempotencyKey,
            cancellationToken);
        execution = executions.AttachCommand(execution.Id, command.Id);
        return Results.Accepted(
            $"/api/mission-executions/{execution.Id}",
            new StartMissionResult(execution, command));
    }
    catch (KeyNotFoundException exception)
    {
        if (execution is not null)
        {
            executions.Fail(execution.Id, "START_FAILED", exception.Message);
        }
        return Results.NotFound(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        if (execution is not null)
        {
            executions.Fail(execution.Id, "START_REJECTED", exception.Message);
        }
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (InvalidOperationException exception)
    {
        if (execution is not null)
        {
            executions.Fail(execution.Id, "START_CONFLICT", exception.Message);
        }
        return Results.Conflict(new { error = exception.Message });
    }
});

app.MapPost("/api/vehicles/{vehicleId}/commands", async (
    string vehicleId,
    CreateCommandRequest request,
    IUaGateway gateway,
    CancellationToken cancellationToken) =>
{
    try
    {
        var command = await gateway.SendCommandAsync(
            vehicleId,
            request.Type,
            request.IdempotencyKey,
            cancellationToken);
        return Results.Accepted($"/api/commands/{command.Id}", command);
    }
    catch (KeyNotFoundException exception)
    {
        return Results.NotFound(new { error = exception.Message });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.MapHub<TelemetryHub>("/hubs/telemetry");

app.Run();

