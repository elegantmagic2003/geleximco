using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface IMissionPreflightService
{
    Task<MissionPreflightAssessment> AssessActiveMissionAsync(
        string vehicleId,
        CancellationToken cancellationToken = default);

    Task<MissionPreflightAssessment> AssessAsync(
        MissionDefinition mission,
        CancellationToken cancellationToken = default);
}

public interface ITerrainElevationProvider
{
    Task<IReadOnlyList<TerrainElevationSample>> SampleAsync(
        IReadOnlyList<GeoCoordinate> positions,
        CancellationToken cancellationToken = default);
}

public interface IObstacleDataProvider
{
    Task<ObstacleProfile> SampleBuildingsAsync(
        IReadOnlyList<GeoCoordinate> positions,
        double horizontalBufferMeters,
        CancellationToken cancellationToken = default);
}

public sealed record GeoCoordinate(double Latitude, double Longitude);

public sealed record TerrainElevationSample(
    double Latitude,
    double Longitude,
    double EllipsoidHeightMeters);

public sealed record ObstacleSurfaceSample(
    double Latitude,
    double Longitude,
    double MaximumHeightAboveGroundMeters,
    IReadOnlyList<string> ObstacleIds,
    double? MaximumEllipsoidHeightMeters = null);

public sealed record ObstacleProfile(
    string Source,
    DateTimeOffset RetrievedAt,
    int ObstacleCount,
    IReadOnlyList<ObstacleSurfaceSample> Samples);
