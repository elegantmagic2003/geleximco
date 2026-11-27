using System.Text.Json.Serialization;
using Ioc.Api;
using Ioc.Api.Endpoints;
using Ioc.Api.Hubs;
using Ioc.Api.Persistence;
using Ioc.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;
using System.Diagnostics;
using Serilog;
using Serilog.Context;
using Serilog.Events;
using Ioc.Api.Security;
using Ioc.Api.Domain;

var synchronizeDockTerrain = args.Contains("--sync-dock-terrain", StringComparer.Ordinal);
var normalizeAltitudes = args.Contains("--normalize-altitudes", StringComparer.Ordinal);
var synchronizeBuildings = args.Contains("--sync-building-data", StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder(args.Where(argument => argument != "--sync-dock-terrain" && argument != "--normalize-altitudes" && argument != "--sync-building-data").ToArray());
builder.Services.AddSerilog((services, logging) => logging
    .ReadFrom.Configuration(builder.Configuration).ReadFrom.Services(services).Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "Ioc.Api").Enrich.WithProperty("Environment", builder.Environment.EnvironmentName));

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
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
builder.Services.AddMemoryCache();
builder.Services.AddIocAuthentication(builder.Environment.IsDevelopment());
builder.Services.AddOptions<MediaStorageOptions>().Bind(builder.Configuration.GetSection(MediaStorageOptions.SectionName))
    .PostConfigure(o =>
    {
        if (!string.IsNullOrWhiteSpace(o.RootPath))
            o.RootPath = Path.GetFullPath(o.RootPath, builder.Environment.ContentRootPath);
    })
    .Validate(o => !string.IsNullOrWhiteSpace(o.RootPath) && Path.IsPathFullyQualified(o.RootPath), "Media storage requires an absolute path.")
    .Validate(o => o.RecordingRetentionDays is >= 0 and <= 3650,
        "Invalid media storage limits.").ValidateOnStart();
builder.Services.AddSingleton<LocalMediaStorage>();
builder.Services.AddSingleton<MediaAssetService>();
builder.Services.AddHostedService<MediaArchiveWorker>();

var databaseConnectionString = builder.Configuration.GetConnectionString("IocDatabase")
    ?? throw new InvalidOperationException("Connection string 'IocDatabase' is required.");
if (synchronizeDockTerrain || normalizeAltitudes)
    databaseConnectionString = new Npgsql.NpgsqlConnectionStringBuilder(databaseConnectionString)
    { ApplicationName = $"ioc-terrain-sync-{Environment.ProcessId}" }.ConnectionString;
builder.Services.AddPooledDbContextFactory<IocDbContext>(options =>
    options.UseNpgsql(
        databaseConnectionString,
        postgres => postgres.UseNetTopologySuite()));
builder.Services.AddSingleton<IMissionExecutionService, DatabaseMissionExecutionService>();
builder.Services.AddSingleton<ITrafficAlertService, DatabaseTrafficAlertService>();
builder.Services.AddSingleton<IVehicleCommandStore, DatabaseVehicleCommandStore>();
builder.Services.AddSingleton<ISimulatorStateStore, DatabaseSimulatorStateStore>();
builder.Services.AddSingleton<SimulatedUaGateway>();
builder.Services.AddTransient<IReturnHomeRoutePlanner, ReturnHomeRoutePlanner>();
builder.Services.AddTransient<IExecutionRoutePreflight, ExecutionRoutePreflight>();
builder.Services.AddTransient<DockTerrainSynchronizer>();
builder.Services.AddTransient<AltitudeDatumNormalizer>();
builder.Services.AddSingleton<IUaGateway>(provider => provider.GetRequiredService<SimulatedUaGateway>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<SimulatedUaGateway>());
builder.Services.AddSingleton<IMissionService, DatabaseMissionService>();
builder.Services.AddSingleton<IMissionPreflightService, MissionPreflightService>();
builder.Services.AddSingleton<IMissionStartService, InMemoryMissionStartService>();
builder.Services.AddSingleton<DatabaseBuildingData>();
builder.Services.AddSingleton<IObstacleDataProvider>(sp => sp.GetRequiredService<DatabaseBuildingData>());
builder.Services.AddSingleton<ILandingMapData>(sp => sp.GetRequiredService<DatabaseBuildingData>());
builder.Services.AddTransient<BuildingDataSynchronizer>();
builder.Services.AddHostedService<BuildingDataSyncWorker>();
builder.Services.AddOptions<BuildingDataOptions>().Bind(builder.Configuration.GetSection(BuildingDataOptions.SectionName))
    .Validate(o => double.IsFinite(o.MaximumAgeHours) && o.MaximumAgeHours >= 24 && o.MaximumAgeHours <= 168, "Building data maximum age must be 24-168 hours.");
builder.Services.Configure<SimulatorOptions>(
    builder.Configuration.GetSection(SimulatorOptions.SectionName));
builder.Services.Configure<PreflightOptions>(
    builder.Configuration.GetSection(PreflightOptions.SectionName));
builder.Services.Configure<CesiumTerrainOptions>(
    builder.Configuration.GetSection(CesiumTerrainOptions.SectionName));
builder.Services.Configure<OsmBuildingsOptions>(
    builder.Configuration.GetSection(OsmBuildingsOptions.SectionName));
builder.Services.Configure<MediaGatewayOptions>(
    builder.Configuration.GetSection(MediaGatewayOptions.SectionName));
builder.Services.AddHttpClient<IMediaStreamService, MediaMtxStreamService>();
builder.Services.AddHttpClient<SurveillanceService>(client => client.Timeout = TimeSpan.FromSeconds(3));
builder.Services.AddTransient<IEmergencyLandingPlanner, EmergencyLandingPlanner>();
builder.Services.AddHttpClient<ITerrainElevationProvider, CesiumTerrainElevationProvider>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip |
            DecompressionMethods.Deflate |
            DecompressionMethods.Brotli
    });
builder.Services.AddHttpClient<OsmBuildingDataSource>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip })
    .ConfigureHttpClient((services, client) =>
    {
        var options = services.GetRequiredService<IOptions<OsmBuildingsOptions>>().Value;
        client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Geleximco-IOC/0.1");
    });

await using var app = builder.Build();

if (synchronizeDockTerrain || normalizeAltitudes || synchronizeBuildings)
{
    await using (var db = await app.Services.GetRequiredService<IDbContextFactory<IocDbContext>>().CreateDbContextAsync())
        await db.Database.MigrateAsync();
    if (synchronizeBuildings)
    {
        var result = await app.Services.GetRequiredService<BuildingDataSynchronizer>().SyncAsync(true, CancellationToken.None);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
        Environment.ExitCode = result.Failed == 0 ? 0 : 1;
        return;
    }
    if (normalizeAltitudes)
    {
        var normalized = await app.Services.GetRequiredService<AltitudeDatumNormalizer>().NormalizeAsync(CancellationToken.None);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(normalized));
        return;
    }
    var report = await app.Services.GetRequiredService<DockTerrainSynchronizer>().SynchronizeAsync(CancellationToken.None);
    foreach (var dock in report)
        Console.WriteLine($"{dock.DockId}: {dock.PreviousHeightMeters:F3} -> {dock.TerrainEllipsoidHeightMeters:F3} m WGS84 ellipsoid");
    return;
}

await DatabaseInitializer.InitializeAsync(app.Services);
await IocAuthentication.InitializeAdminAsync(app.Services, app.Configuration);
await using (var db = await app.Services.GetRequiredService<IDbContextFactory<IocDbContext>>().CreateDbContextAsync())
    await AltitudeDatumNormalizer.RequireCanonicalAsync(db, CancellationToken.None);

app.Use(async (context, next) =>
{
    var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Trace-Id"] = traceId;
        return Task.CompletedTask;
    });
    using (LogContext.PushProperty("TraceId", traceId))
    using (LogContext.PushProperty("VehicleId", context.Request.RouteValues.GetValueOrDefault("vehicleId")))
    using (LogContext.PushProperty("ExecutionId", context.Request.RouteValues.GetValueOrDefault("executionId")))
        await next();
});
app.UseSerilogRequestLogging(options => options.GetLevel = (context, _, exception) =>
    exception is not null || context.Response.StatusCode >= 500 ? LogEventLevel.Error :
    context.Response.StatusCode >= 400 ? LogEventLevel.Debug :
    HttpMethods.IsGet(context.Request.Method) || context.Request.Path.StartsWithSegments("/hubs") ? LogEventLevel.Debug : LogEventLevel.Information);
// Audit observes the final response; it performs no database work before the security checks.
app.UseIocAudit();
app.UseExceptionHandler();
app.UseCors();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    using var userLog = LogContext.PushProperty("UserId", context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value);
    await next();
});
app.UseAuthorization();
app.UseRateLimiter();
app.UseIocCsrf();

app.MapAccountEndpoints();
app.MapMediaEndpoints();
app.MapSurveillanceEndpoints();
app.MapSystemEndpoints();
app.MapDeviceEndpoints();
app.MapTrafficAlertEndpoints();
app.MapMissionEndpoints();
app.MapMissionExecutionEndpoints();
app.MapBuildingDataEndpoints();

app.MapHub<TelemetryHub>("/hubs/telemetry", options => options.CloseOnAuthenticationExpiration = true).RequireAuthorization(Permissions.DevicesRead);

app.Run();

public partial class Program;

