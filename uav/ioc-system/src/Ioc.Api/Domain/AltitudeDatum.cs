namespace Ioc.Api.Domain;

// All operational altitude values are absolute WGS84 ellipsoid heights in metres.
// Clearance and building height above ground are distances, not alternate altitude datums.
public static class AltitudeDatum
{
    public const double MinimumMeters = -1000;
    public const double MaximumMeters = 500;
    public static bool IsValid(double height) => double.IsFinite(height) && height is >= MinimumMeters and <= MaximumMeters;
    public static double ObstacleTop(double terrainHeight, double heightAboveGround) => terrainHeight + heightAboveGround;
}
