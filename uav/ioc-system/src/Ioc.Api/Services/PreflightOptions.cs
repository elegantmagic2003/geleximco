namespace Ioc.Api.Services;

public sealed class PreflightOptions
{
    public const string SectionName = "Preflight";

    public double RequiredBatteryReservePercent { get; init; } = 20;
    public int TakeoffAndLandingAllowanceSeconds { get; init; } = 30;
    public double TakeoffAltitudeMeters { get; init; } = 80;
    public int AssessmentValiditySeconds { get; init; } = 30;
    public int MaximumTelemetryAgeSeconds { get; init; } = 10;
    public double MinimumTerrainClearanceMeters { get; init; } = 30;
    public double TerrainSampleSpacingMeters { get; init; } = 50;
    public int MaximumTerrainSamples { get; init; } = 2000;
    public double ReturnToHomeAltitudeMeters { get; init; } = 60;
    public double MaximumReturnHomeAltitudeMeters { get; init; } = 500;
    public double MaximumReturnHomeDetourMeters { get; init; } = 300;
    public double ReturnToHomeSpeedMetersPerSecond { get; init; } = 12.5;
    public double ObstacleSampleSpacingMeters { get; init; } = 5;
    public double ObstacleHorizontalBufferMeters { get; init; } = 5;
    public double MinimumObstacleClearanceMeters { get; init; } = 15;
}

public sealed class CesiumTerrainOptions
{
    public const string SectionName = "CesiumTerrain";

    public string IonApiBaseUrl { get; init; } = "https://api.cesium.com/";
    public long AssetId { get; init; } = 1;
    public string AccessToken { get; init; } = string.Empty;
    public int SampleLevel { get; init; } = 14;
    public int TileCacheMinutes { get; init; } = 30;
}

public sealed class OsmBuildingsOptions
{
    public const string SectionName = "OsmBuildings";

    public string OverpassApiUrl { get; init; } = "https://maps.mail.ru/osm/tools/overpass/api/interpreter";
    public string OsmMapApiUrl { get; init; } = "https://api.openstreetmap.org/api/0.6/map";
    public int RequestTimeoutSeconds { get; init; } = 25;
    public int CacheMinutes { get; init; } = 5;
    public double DefaultBuildingHeightMeters { get; init; } = 3;
    public double MetersPerBuildingLevel { get; init; } = 3;
}
