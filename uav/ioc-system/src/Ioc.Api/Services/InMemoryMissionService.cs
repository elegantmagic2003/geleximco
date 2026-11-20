using System.Collections.Concurrent;
using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public sealed class InMemoryMissionService : IMissionService
{
    private const int MaximumWaypointCount = 100;
    private readonly ConcurrentDictionary<Guid, MissionDefinition> _missions = new();
    private readonly IUaGateway _gateway;

    public InMemoryMissionService(IUaGateway gateway)
    {
        _gateway = gateway;
    }

    public IReadOnlyCollection<MissionDefinition> GetMissions(string? vehicleId = null) =>
        _missions.Values
            .Where(mission => mission.Status != MissionDefinitionStatus.Deleted)
            .Where(mission => vehicleId is null || mission.VehicleId.Equals(vehicleId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(mission => mission.UpdatedAt)
            .ToArray();

    public MissionDefinition? GetMission(Guid missionId) => _missions.GetValueOrDefault(missionId);

    public MissionDefinition? GetActiveMission(string vehicleId) =>
        _missions.Values.SingleOrDefault(mission =>
            mission.VehicleId.Equals(vehicleId, StringComparison.OrdinalIgnoreCase) &&
            mission.Status == MissionDefinitionStatus.Active);

    public MissionValidationResult Validate(SaveMissionDefinitionRequest request)
    {
        var errors = new List<string>();
        var vehicle = _gateway.GetVehicle(request.VehicleId);
        var homeDock = vehicle is null ? null : _gateway.GetDock(vehicle.HomeDockId);

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            errors.Add("Mission name is required.");
        }
        else if (request.Name.Trim().Length > 120)
        {
            errors.Add("Mission name cannot exceed 120 characters.");
        }

        if (vehicle is null)
        {
            errors.Add($"Vehicle '{request.VehicleId}' was not found.");
        }
        else if (!vehicle.Online)
        {
            errors.Add($"Vehicle '{request.VehicleId}' is offline.");
        }

        if (homeDock is null)
        {
            errors.Add("The vehicle Home Dock was not found.");
        }

        if (request.Waypoints.Count < 1)
        {
            errors.Add("A mission requires at least one waypoint.");
        }
        else if (request.Waypoints.Count > MaximumWaypointCount)
        {
            errors.Add($"A mission cannot contain more than {MaximumWaypointCount} waypoints.");
        }

        for (var index = 0; index < request.Waypoints.Count; index++)
        {
            var waypoint = request.Waypoints[index];
            var displayIndex = index + 1;
            if (waypoint.Latitude is < -90 or > 90 || waypoint.Longitude is < -180 or > 180)
            {
                errors.Add($"Waypoint {displayIndex} has invalid coordinates.");
            }

            if (!AltitudeDatum.IsValid(waypoint.AltitudeMeters))
            {
                errors.Add($"Waypoint {displayIndex} requires a finite WGS84 ellipsoid height between -1000 and 500 m.");
            }

            if (waypoint.AltitudeReference != AltitudeReference.Wgs84Ellipsoid)
            {
                errors.Add($"Waypoint {displayIndex} must use the system WGS84 ellipsoid datum.");
            }

            if (waypoint.SpeedMetersPerSecond is < 1 or > 30)
            {
                errors.Add($"Waypoint {displayIndex} speed must be between 1 and 30 m/s in the simulator.");
            }

            if (waypoint.HoldSeconds is < 0 or > 600)
            {
                errors.Add($"Waypoint {displayIndex} hold time must be between 0 and 600 seconds.");
            }

            if (index > 0)
            {
                var previous = request.Waypoints[index - 1];
                if (Math.Abs(previous.Latitude - waypoint.Latitude) < 0.0000001 &&
                    Math.Abs(previous.Longitude - waypoint.Longitude) < 0.0000001)
                {
                    errors.Add($"Waypoint {displayIndex} duplicates the previous waypoint.");
                }
            }
        }

        var distance = homeDock is null
            ? 0
            : CalculateClosedRouteDistance(homeDock.Latitude, homeDock.Longitude, request.Waypoints);
        var duration = EstimateDuration(request.Waypoints, distance);
        return new MissionValidationResult(errors.Count == 0, errors, distance, duration);
    }

    public MissionDefinition Create(SaveMissionDefinitionRequest request)
    {
        var validation = Validate(request);
        ThrowIfInvalid(validation);
        var vehicle = _gateway.GetVehicle(request.VehicleId)!;
        var now = DateTimeOffset.UtcNow;
        var mission = new MissionDefinition(
            Guid.NewGuid(),
            request.Name.Trim(),
            vehicle.Id,
            vehicle.HomeDockId,
            request.Type,
            1,
            MissionDefinitionStatus.Draft,
            ToWaypoints(request.Waypoints),
            validation.EstimatedDistanceMeters,
            validation.EstimatedDurationSeconds,
            now,
            now);
        _missions[mission.Id] = mission;
        return mission;
    }

    public MissionDefinition Update(Guid missionId, SaveMissionDefinitionRequest request)
    {
        if (!_missions.TryGetValue(missionId, out var current))
        {
            throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        }

        if (current.Status != MissionDefinitionStatus.Draft)
        {
            throw new InvalidOperationException("Only draft routes can be edited. Unset the route before editing.");
        }

        var validation = Validate(request);
        ThrowIfInvalid(validation);
        var vehicle = _gateway.GetVehicle(request.VehicleId)!;
        var updated = current with
        {
            Name = request.Name.Trim(),
            VehicleId = vehicle.Id,
            HomeDockId = vehicle.HomeDockId,
            Type = request.Type,
            Version = current.Version + 1,
            Waypoints = ToWaypoints(request.Waypoints),
            EstimatedDistanceMeters = validation.EstimatedDistanceMeters,
            EstimatedDurationSeconds = validation.EstimatedDurationSeconds,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _missions[missionId] = updated;
        return updated;
    }

    public MissionDefinition SetActive(Guid missionId)
    {
        if (!_missions.TryGetValue(missionId, out var current))
        {
            throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        }
        if (current.Status == MissionDefinitionStatus.Deleted)
            throw new InvalidOperationException("Deleted routes cannot be activated.");

        var request = new SaveMissionDefinitionRequest(
            current.Name,
            current.VehicleId,
            current.Type,
            current.Waypoints.Select(waypoint => new MissionWaypointInput(
                waypoint.Latitude,
                waypoint.Longitude,
                waypoint.AltitudeMeters,
                waypoint.AltitudeReference,
                waypoint.SpeedMetersPerSecond,
                waypoint.HoldSeconds)).ToArray());
        ThrowIfInvalid(Validate(request));

        foreach (var mission in _missions.Values.Where(mission =>
                     mission.VehicleId.Equals(current.VehicleId, StringComparison.OrdinalIgnoreCase) &&
                     mission.Status == MissionDefinitionStatus.Active &&
                     mission.Id != missionId))
        {
            _missions[mission.Id] = mission with
            {
                Status = MissionDefinitionStatus.Draft,
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }

        var active = current with
        {
            Status = MissionDefinitionStatus.Active,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _missions[missionId] = active;
        return active;
    }

    public void Delete(Guid missionId)
    {
        if (!_missions.TryGetValue(missionId, out var current))
            throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        if (current.Status == MissionDefinitionStatus.Active)
            throw new InvalidOperationException("Unset the route from the UAV before deleting it.");
        _missions[missionId] = current with { Status = MissionDefinitionStatus.Deleted, UpdatedAt = DateTimeOffset.UtcNow };
    }

    public MissionDefinition UnsetActive(Guid missionId)
    {
        if (!_missions.TryGetValue(missionId, out var current))
            throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        if (current.Status == MissionDefinitionStatus.Deleted)
            throw new InvalidOperationException("Deleted routes cannot be unset.");
        if (current.Status == MissionDefinitionStatus.Draft) return current;
        var draft = current with { Status = MissionDefinitionStatus.Draft, UpdatedAt = DateTimeOffset.UtcNow };
        _missions[missionId] = draft;
        return draft;
    }

    private static IReadOnlyList<MissionWaypoint> ToWaypoints(IReadOnlyList<MissionWaypointInput> waypoints) =>
        waypoints.Select((waypoint, index) => new MissionWaypoint(
            index + 1,
            waypoint.Latitude,
            waypoint.Longitude,
            waypoint.AltitudeMeters,
            waypoint.AltitudeReference,
            waypoint.SpeedMetersPerSecond,
            waypoint.HoldSeconds)).ToArray();

    private static void ThrowIfInvalid(MissionValidationResult validation)
    {
        if (!validation.IsValid)
        {
            throw new MissionValidationException(validation.Errors);
        }
    }

    private static double CalculateClosedRouteDistance(
        double homeLatitude,
        double homeLongitude,
        IReadOnlyList<MissionWaypointInput> waypoints)
    {
        var total = 0d;
        var previousLatitude = homeLatitude;
        var previousLongitude = homeLongitude;
        foreach (var waypoint in waypoints)
        {
            total += HaversineMeters(previousLatitude, previousLongitude, waypoint.Latitude, waypoint.Longitude);
            previousLatitude = waypoint.Latitude;
            previousLongitude = waypoint.Longitude;
        }

        if (waypoints.Count > 0)
        {
            total += HaversineMeters(previousLatitude, previousLongitude, homeLatitude, homeLongitude);
        }

        return total;
    }

    private static int EstimateDuration(IReadOnlyList<MissionWaypointInput> waypoints, double distanceMeters)
    {
        var averageSpeed = waypoints.Count == 0 ? 1 : waypoints.Average(waypoint => waypoint.SpeedMetersPerSecond);
        return (int)Math.Ceiling(distanceMeters / Math.Max(averageSpeed, 1) + waypoints.Sum(waypoint => waypoint.HoldSeconds));
    }

    private static double HaversineMeters(double latitude1, double longitude1, double latitude2, double longitude2)
    {
        const double earthRadius = 6_371_000;
        var lat1 = latitude1 * Math.PI / 180;
        var lat2 = latitude2 * Math.PI / 180;
        var deltaLat = (latitude2 - latitude1) * Math.PI / 180;
        var deltaLon = (longitude2 - longitude1) * Math.PI / 180;
        var a = Math.Sin(deltaLat / 2) * Math.Sin(deltaLat / 2) +
                Math.Cos(lat1) * Math.Cos(lat2) *
                Math.Sin(deltaLon / 2) * Math.Sin(deltaLon / 2);
        return earthRadius * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }
}
