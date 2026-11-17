namespace Ioc.Api.Services;

// Shared terrain/building inputs for mission preflight and emergency return planning.
public static class FlightCorridorPreflight
{
    public static async Task<(IReadOnlyList<TerrainElevationSample> Terrain, ObstacleProfile Obstacles)> SampleAsync(
        ITerrainElevationProvider terrain, IObstacleDataProvider obstacles,
        IReadOnlyList<GeoCoordinate> positions, double bufferMeters, CancellationToken cancellationToken)
    {
        var elevations = await terrain.SampleAsync(positions, cancellationToken);
        var profile = await obstacles.SampleBuildingsAsync(positions, bufferMeters, cancellationToken);
        if (elevations.Count != positions.Count || profile.Samples.Count != positions.Count)
            throw new InvalidOperationException("Preflight returned an incomplete flight corridor profile.");
        for (var index = 0; index < positions.Count; index++)
        {
            var position = positions[index];
            var elevation = elevations[index];
            var building = profile.Samples[index];
            if (!double.IsFinite(elevation.EllipsoidHeightMeters) ||
                !double.IsFinite(elevation.Latitude) || !double.IsFinite(elevation.Longitude) ||
                !double.IsFinite(building.Latitude) || !double.IsFinite(building.Longitude) ||
                !double.IsFinite(building.MaximumHeightAboveGroundMeters) || building.MaximumHeightAboveGroundMeters < 0 ||
                Math.Abs(elevation.Latitude - position.Latitude) > 1e-8 ||
                Math.Abs(elevation.Longitude - position.Longitude) > 1e-8 ||
                Math.Abs(building.Latitude - position.Latitude) > 1e-8 ||
                Math.Abs(building.Longitude - position.Longitude) > 1e-8)
                throw new InvalidOperationException("Preflight returned an invalid flight corridor profile.");
        }
        return (elevations, profile with { Samples = profile.Samples.Select((sample, index) => sample with {
            MaximumEllipsoidHeightMeters = Domain.AltitudeDatum.ObstacleTop(elevations[index].EllipsoidHeightMeters, sample.MaximumHeightAboveGroundMeters)
        }).ToArray() });
    }
}
