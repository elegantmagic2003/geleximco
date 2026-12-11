namespace Ioc.Api.Services;

public sealed class PreflightOptions
{
    public const string SectionName = "Preflight";

    public double RequiredBatteryReservePercent { get; init; } = 20;
    public int TakeoffAndLandingAllowanceSeconds { get; init; } = 30;
    public double TakeoffAltitudeMeters { get; init; } = 80;
    public double ClimbSpeedMetersPerSecond { get; init; } = 8;
    public double DescentSpeedMetersPerSecond { get; init; } = 5;
    public int AssessmentValiditySeconds { get; init; } = 30;
    public int MaximumTelemetryAgeSeconds { get; init; } = 10;
    public double MinimumTerrainClearanceMeters { get; init; } = 30;
    public double TerrainSampleSpacingMeters { get; init; } = 50;
    public int MaximumTerrainSamples { get; init; } = 2000;
    public int MaximumReturnHomeSamples { get; init; } = 4000;
    public double ReturnToHomeAltitudeMeters { get; init; } = 60;
    public double MaximumReturnHomeAltitudeMeters { get; init; } = 500;
    public double MaximumReturnHomeDetourMeters { get; init; } = 300;
    public double ReturnToHomeSpeedMetersPerSecond { get; init; } = 12.5;
    public double ObstacleSampleSpacingMeters { get; init; } = 5;
    public double ObstacleHorizontalBufferMeters { get; init; } = 5;
    public double MinimumObstacleClearanceMeters { get; init; } = 15;
    public double EmergencyLandingSearchRadiusMeters { get; init; } = 300;
    public double EmergencyLandingPadRadiusMeters { get; init; } = 5;
    public double EmergencyLandingMaximumSlopeDegrees { get; init; } = 5;
    public double EmergencyLandingSpeedMetersPerSecond { get; init; } = 8;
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

    public string OsmMapApiUrl { get; init; } = "https://api.openstreetmap.org/api/0.6/map";
    public int RequestTimeoutSeconds { get; init; } = 30;
    public double DefaultBuildingHeightMeters { get; init; } = 3;
    public double MetersPerBuildingLevel { get; init; } = 3;
}

public sealed class BuildingDataOptions
{
    public const string SectionName = "BuildingData";
    public bool SyncEnabled { get; init; } = true;
    public double South { get; init; } = 20.980;
    public double West { get; init; } = 105.845;
    public double North { get; init; } = 21.000;
    public double East { get; init; } = 105.870;
    public double MaximumAgeHours { get; init; } = 48;
    public string? CorridorGeoJson { get; init; }
    public double CorridorBufferMeters { get; init; } = 1000;
    public BuildingDataBounds[] AdditionalAreas { get; init; } = [];
}
