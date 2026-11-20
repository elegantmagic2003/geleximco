using System.Data;
using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed class DatabaseMissionService(
    IDbContextFactory<IocDbContext> contextFactory,
    IUaGateway gateway) : IMissionService
{
    private const int MaximumWaypointCount = 100;

    public IReadOnlyCollection<MissionDefinition> GetMissions(string? vehicleId = null)
    {
        using var db = contextFactory.CreateDbContext();
        var query = db.MissionDefinitions.AsNoTracking().Include(item => item.Waypoints)
            .Where(item => item.Status != MissionDefinitionStatus.Deleted);
        if (vehicleId is not null)
        {
            query = query.Where(item => item.VehicleId == vehicleId);
        }

        return query.OrderByDescending(item => item.UpdatedAt)
            .AsEnumerable()
            .Select(item => item.ToDomain())
            .ToArray();
    }

    public MissionDefinition? GetMission(Guid missionId)
    {
        using var db = contextFactory.CreateDbContext();
        return db.MissionDefinitions.AsNoTracking()
            .Include(item => item.Waypoints)
            .SingleOrDefault(item => item.Id == missionId)
            ?.ToDomain();
    }

    public MissionDefinition? GetActiveMission(string vehicleId)
    {
        using var db = contextFactory.CreateDbContext();
        return db.MissionDefinitions.AsNoTracking()
            .Include(item => item.Waypoints)
            .SingleOrDefault(item => item.VehicleId == vehicleId && item.Status == MissionDefinitionStatus.Active)
            ?.ToDomain();
    }

    public MissionValidationResult Validate(SaveMissionDefinitionRequest request)
    {
        var errors = new List<string>();
        var vehicle = gateway.GetVehicle(request.VehicleId);
        var homeDock = vehicle is null ? null : gateway.GetDock(vehicle.HomeDockId);

        if (string.IsNullOrWhiteSpace(request.Name)) errors.Add("Mission name is required.");
        else if (request.Name.Trim().Length > 120) errors.Add("Mission name cannot exceed 120 characters.");

        if (vehicle is null) errors.Add($"Vehicle '{request.VehicleId}' was not found.");
        else if (!vehicle.Online) errors.Add($"Vehicle '{request.VehicleId}' is offline.");
        if (homeDock is null) errors.Add("The vehicle Home Dock was not found.");

        if (request.Waypoints.Count < 1) errors.Add("A mission requires at least one waypoint.");
        else if (request.Waypoints.Count > MaximumWaypointCount)
            errors.Add($"A mission cannot contain more than {MaximumWaypointCount} waypoints.");

        for (var index = 0; index < request.Waypoints.Count; index++)
        {
            var waypoint = request.Waypoints[index];
            var displayIndex = index + 1;
            if (waypoint.Latitude is < -90 or > 90 || waypoint.Longitude is < -180 or > 180)
                errors.Add($"Waypoint {displayIndex} has invalid coordinates.");
            if (!AltitudeDatum.IsValid(waypoint.AltitudeMeters))
                errors.Add($"Waypoint {displayIndex} requires a finite WGS84 ellipsoid height between -1000 and 500 m.");
            if (waypoint.AltitudeReference != AltitudeReference.Wgs84Ellipsoid)
                errors.Add($"Waypoint {displayIndex} must use the system WGS84 ellipsoid datum.");
            if (waypoint.SpeedMetersPerSecond is < 1 or > 30)
                errors.Add($"Waypoint {displayIndex} speed must be between 1 and 30 m/s in the simulator.");
            if (waypoint.HoldSeconds is < 0 or > 600)
                errors.Add($"Waypoint {displayIndex} hold time must be between 0 and 600 seconds.");
            if (index > 0)
            {
                var previous = request.Waypoints[index - 1];
                if (Math.Abs(previous.Latitude - waypoint.Latitude) < 0.0000001 &&
                    Math.Abs(previous.Longitude - waypoint.Longitude) < 0.0000001)
                    errors.Add($"Waypoint {displayIndex} duplicates the previous waypoint.");
            }
        }

        var distance = homeDock is null ? 0 : CalculateClosedRouteDistance(
            homeDock.Latitude, homeDock.Longitude, request.Waypoints);
        var averageSpeed = request.Waypoints.Count == 0
            ? 1
            : request.Waypoints.Average(item => item.SpeedMetersPerSecond);
        var duration = (int)Math.Ceiling(
            distance / Math.Max(averageSpeed, 1) + request.Waypoints.Sum(item => item.HoldSeconds));
        return new MissionValidationResult(errors.Count == 0, errors, distance, duration);
    }

    public MissionDefinition Create(SaveMissionDefinitionRequest request)
    {
        var validation = Validate(request);
        ThrowIfInvalid(validation);
        var vehicle = gateway.GetVehicle(request.VehicleId)!;
        var now = DateTimeOffset.UtcNow;
        var entity = new MissionDefinitionEntity
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            VehicleId = vehicle.Id,
            HomeDockId = vehicle.HomeDockId,
            Type = request.Type,
            Version = 1,
            Status = MissionDefinitionStatus.Draft,
            EstimatedDistanceMeters = validation.EstimatedDistanceMeters,
            EstimatedDurationSeconds = validation.EstimatedDurationSeconds,
            CreatedAt = now,
            UpdatedAt = now,
            Waypoints = ToWaypointEntities(request.Waypoints)
        };
        using var db = contextFactory.CreateDbContext();
        db.MissionDefinitions.Add(entity);
        db.SaveChanges();
        return entity.ToDomain();
    }

    public MissionDefinition Update(Guid missionId, SaveMissionDefinitionRequest request)
    {
        using var db = contextFactory.CreateDbContext();
        var entity = db.MissionDefinitions.Include(item => item.Waypoints)
            .SingleOrDefault(item => item.Id == missionId)
            ?? throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        if (entity.Status != MissionDefinitionStatus.Draft)
            throw new InvalidOperationException("Only draft routes can be edited. Unset the route before editing.");
        var validation = Validate(request);
        ThrowIfInvalid(validation);

        using var transaction = db.Database.BeginTransaction();
        // Free the unique (definition, sequence) slots before inserting replacement waypoints.
        db.MissionWaypoints.RemoveRange(entity.Waypoints);
        entity.Waypoints = [];
        SaveWithConcurrency(db, "Mission was changed by another request.");

        var vehicle = gateway.GetVehicle(request.VehicleId)!;
        entity.Name = request.Name.Trim();
        entity.VehicleId = vehicle.Id;
        entity.HomeDockId = vehicle.HomeDockId;
        entity.Type = request.Type;
        entity.Version++;
        entity.EstimatedDistanceMeters = validation.EstimatedDistanceMeters;
        entity.EstimatedDurationSeconds = validation.EstimatedDurationSeconds;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        entity.Waypoints = ToWaypointEntities(request.Waypoints);
        db.MissionWaypoints.AddRange(entity.Waypoints);
        SaveWithConcurrency(db, "Mission was changed by another request.");
        transaction.Commit();
        return entity.ToDomain();
    }

    public MissionDefinition SetActive(Guid missionId)
    {
        using var db = contextFactory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction(IsolationLevel.Serializable);
        var current = db.MissionDefinitions.Include(item => item.Waypoints)
            .SingleOrDefault(item => item.Id == missionId)
            ?? throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        if (current.Status == MissionDefinitionStatus.Deleted)
            throw new InvalidOperationException("Deleted routes cannot be activated.");
        var request = new SaveMissionDefinitionRequest(
            current.Name,
            current.VehicleId,
            current.Type,
            current.Waypoints.OrderBy(item => item.Sequence).Select(item => new MissionWaypointInput(
                item.Location.Y, item.Location.X, item.AltitudeMeters,
                item.AltitudeReference,
                item.SpeedMetersPerSecond, item.HoldSeconds)).ToArray());
        ThrowIfInvalid(Validate(request));

        var now = DateTimeOffset.UtcNow;
        var previous = db.MissionDefinitions.Where(item =>
            item.VehicleId == current.VehicleId &&
            item.Status == MissionDefinitionStatus.Active &&
            item.Id != current.Id).ToArray();
        foreach (var item in previous)
        {
            item.Status = MissionDefinitionStatus.Draft;
            item.UpdatedAt = now;
        }

        // Flush deactivations first. PostgreSQL checks the partial unique index
        // per statement, while EF does not guarantee that these updates are
        // ordered before activating the new definition in a single batch.
        // Both saves remain atomic because they share the serializable transaction.
        if (previous.Length > 0)
            SaveWithConcurrency(db, "Active mission was changed by another request.");

        current.Status = MissionDefinitionStatus.Active;
        current.UpdatedAt = now;
        SaveWithConcurrency(db, "Active mission was changed by another request.");
        transaction.Commit();
        return current.ToDomain();
    }

    public void Delete(Guid missionId)
    {
        using var db = contextFactory.CreateDbContext();
        var entity = db.MissionDefinitions.SingleOrDefault(item => item.Id == missionId)
            ?? throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        if (entity.Status == MissionDefinitionStatus.Deleted) return;
        if (entity.Status == MissionDefinitionStatus.Active)
            throw new InvalidOperationException("Unset the route from the UAV before deleting it.");
        entity.Status = MissionDefinitionStatus.Deleted;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        SaveWithConcurrency(db, "Mission was changed by another request.");
    }

    public MissionDefinition UnsetActive(Guid missionId)
    {
        using var db = contextFactory.CreateDbContext();
        var entity = db.MissionDefinitions.Include(item => item.Waypoints)
            .SingleOrDefault(item => item.Id == missionId)
            ?? throw new KeyNotFoundException($"Mission '{missionId}' was not found.");
        if (entity.Status == MissionDefinitionStatus.Deleted)
            throw new InvalidOperationException("Deleted routes cannot be unset.");
        if (entity.Status == MissionDefinitionStatus.Draft) return entity.ToDomain();
        entity.Status = MissionDefinitionStatus.Draft;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        SaveWithConcurrency(db, "Mission was changed by another request.");
        return entity.ToDomain();
    }

    private static List<MissionWaypointEntity> ToWaypointEntities(IReadOnlyList<MissionWaypointInput> waypoints) =>
        waypoints.Select((item, index) => new MissionWaypointEntity
        {
            Id = Guid.NewGuid(),
            Sequence = index + 1,
            Location = PersistenceMapper.Point(item.Latitude, item.Longitude),
            AltitudeMeters = item.AltitudeMeters,
            AltitudeReference = item.AltitudeReference,
            SpeedMetersPerSecond = item.SpeedMetersPerSecond,
            HoldSeconds = item.HoldSeconds
        }).ToList();

    private static void SaveWithConcurrency(IocDbContext db, string message)
    {
        try { db.SaveChanges(); }
        catch (DbUpdateConcurrencyException exception) { throw new InvalidOperationException(message, exception); }
    }

    private static void ThrowIfInvalid(MissionValidationResult validation)
    {
        if (!validation.IsValid) throw new MissionValidationException(validation.Errors);
    }

    private static double CalculateClosedRouteDistance(
        double homeLatitude, double homeLongitude, IReadOnlyList<MissionWaypointInput> waypoints)
    {
        var total = 0d;
        var latitude = homeLatitude;
        var longitude = homeLongitude;
        foreach (var waypoint in waypoints)
        {
            total += HaversineMeters(latitude, longitude, waypoint.Latitude, waypoint.Longitude);
            latitude = waypoint.Latitude;
            longitude = waypoint.Longitude;
        }
        if (waypoints.Count > 0) total += HaversineMeters(latitude, longitude, homeLatitude, homeLongitude);
        return total;
    }

    private static double HaversineMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double radius = 6_371_000;
        var a1 = lat1 * Math.PI / 180;
        var a2 = lat2 * Math.PI / 180;
        var deltaLat = (lat2 - lat1) * Math.PI / 180;
        var deltaLon = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(deltaLat / 2) * Math.Sin(deltaLat / 2) +
                Math.Cos(a1) * Math.Cos(a2) * Math.Sin(deltaLon / 2) * Math.Sin(deltaLon / 2);
        return radius * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }
}
