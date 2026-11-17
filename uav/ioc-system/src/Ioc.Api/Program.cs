using System.Text.Json.Serialization;
using Ioc.Api;
using Ioc.Api.Endpoints;
using Ioc.Api.Hubs;
using Ioc.Api.Persistence;
using Ioc.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;

var builder = WebApplication.CreateBuilder(args);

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

var databaseConnectionString = builder.Configuration.GetConnectionString("IocDatabase")
    ?? throw new InvalidOperationException("Connection string 'IocDatabase' is required.");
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
builder.Services.AddSingleton<IUaGateway>(provider => provider.GetRequiredService<SimulatedUaGateway>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<SimulatedUaGateway>());
builder.Services.AddSingleton<IMissionService, DatabaseMissionService>();
builder.Services.AddSingleton<IMissionPreflightService, MissionPreflightService>();
builder.Services.AddSingleton<IMissionStartService, InMemoryMissionStartService>();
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
builder.Services.AddHttpClient<ITerrainElevationProvider, CesiumTerrainElevationProvider>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip |
            DecompressionMethods.Deflate |
            DecompressionMethods.Brotli
    });
builder.Services.AddHttpClient<IObstacleDataProvider, OsmBuildingObstacleProvider>()
    .ConfigureHttpClient((services, client) =>
    {
        var options = services.GetRequiredService<IOptions<OsmBuildingsOptions>>().Value;
        client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds + 5);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Geleximco-IOC/0.1");
    });

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services);

app.UseExceptionHandler();
app.UseCors();

app.MapSystemEndpoints();
app.MapDeviceEndpoints();
app.MapTrafficAlertEndpoints();
app.MapMissionEndpoints();
app.MapMissionExecutionEndpoints();

app.MapHub<TelemetryHub>("/hubs/telemetry");

app.Run();

