using System.Globalization;
using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed class DatabaseTrafficAlertService(
    IDbContextFactory<IocDbContext> contextFactory) : ITrafficAlertService
{
    public IReadOnlyCollection<TrafficAlert> GetAlerts(
        TrafficAlertStatus? status = null,
        TrafficAlertType? type = null,
        AlertSeverity? severity = null)
    {
        using var db = contextFactory.CreateDbContext();
        var query = db.TrafficAlerts.AsNoTracking().AsQueryable();
        if (status.HasValue) query = query.Where(item => item.Status == status.Value);
        if (type.HasValue) query = query.Where(item => item.Type == type.Value);
        if (severity.HasValue) query = query.Where(item => item.Severity == severity.Value);
        return query.OrderByDescending(item => item.DetectedAt)
            .AsEnumerable().Select(item => item.ToDomain()).ToArray();
    }

    public TrafficAlert? GetAlert(Guid alertId)
    {
        using var db = contextFactory.CreateDbContext();
        return db.TrafficAlerts.AsNoTracking().SingleOrDefault(item => item.Id == alertId)?.ToDomain();
    }

    public TrafficAlertValidationResult Validate(SaveTrafficAlertRequest request)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(request.Title)) errors.Add("Alert title is required.");
        else if (request.Title.Trim().Length > 200) errors.Add("Alert title cannot exceed 200 characters.");
        if (request.Description?.Length > 2_000) errors.Add("Alert description cannot exceed 2000 characters.");
        if (request.Latitude is < -90 or > 90 || request.Longitude is < -180 or > 180)
            errors.Add("Alert coordinates are invalid.");
        if (request.DetectedAt == default) errors.Add("Detected time is required.");
        if (request.SourceType != AlertSourceType.Manual && string.IsNullOrWhiteSpace(request.SourceId))
            errors.Add("Source ID is required for non-manual alerts.");
        return new TrafficAlertValidationResult(errors.Count == 0, errors);
    }

    public TrafficAlert Create(SaveTrafficAlertRequest request)
    {
        ThrowIfInvalid(Validate(request));
        var now = DateTimeOffset.UtcNow;
        var entity = new TrafficAlertEntity
        {
            Id = Guid.NewGuid(),
            Code = string.Create(CultureInfo.InvariantCulture, $"ALT-{now:yyyyMMdd}-{Guid.NewGuid():N}")[..21].ToUpperInvariant(),
            Title = request.Title.Trim(),
            Description = Normalize(request.Description),
            Type = request.Type,
            Severity = request.Severity,
            Status = TrafficAlertStatus.New,
            Location = PersistenceMapper.Point(request.Latitude, request.Longitude),
            RoadSegment = Normalize(request.RoadSegment),
            Direction = Normalize(request.Direction),
            Lane = Normalize(request.Lane),
            KilometerMarker = Normalize(request.KilometerMarker),
            SourceType = request.SourceType,
            SourceId = Normalize(request.SourceId),
            DetectedAt = request.DetectedAt,
            CreatedAt = now,
            UpdatedAt = now
        };
        using var db = contextFactory.CreateDbContext();
        db.TrafficAlerts.Add(entity);
        db.SaveChanges();
        return entity.ToDomain();
    }

    public TrafficAlert Update(Guid alertId, SaveTrafficAlertRequest request)
    {
        ThrowIfInvalid(Validate(request));
        return UpdateExisting(alertId, entity =>
        {
            entity.Title = request.Title.Trim();
            entity.Description = Normalize(request.Description);
            entity.Type = request.Type;
            entity.Severity = request.Severity;
            entity.Location = PersistenceMapper.Point(request.Latitude, request.Longitude);
            entity.RoadSegment = Normalize(request.RoadSegment);
            entity.Direction = Normalize(request.Direction);
            entity.Lane = Normalize(request.Lane);
            entity.KilometerMarker = Normalize(request.KilometerMarker);
            entity.SourceType = request.SourceType;
            entity.SourceId = Normalize(request.SourceId);
            entity.DetectedAt = request.DetectedAt;
            entity.UpdatedAt = DateTimeOffset.UtcNow;
        });
    }

    public TrafficAlert ChangeStatus(Guid alertId, TrafficAlertStatus status) =>
        UpdateExisting(alertId, entity =>
        {
            var now = DateTimeOffset.UtcNow;
            entity.Status = status;
            entity.UpdatedAt = now;
            entity.ResolvedAt = status is TrafficAlertStatus.Resolved or TrafficAlertStatus.Dismissed ? now : null;
        });

    private TrafficAlert UpdateExisting(Guid alertId, Action<TrafficAlertEntity> change)
    {
        using var db = contextFactory.CreateDbContext();
        var entity = db.TrafficAlerts.SingleOrDefault(item => item.Id == alertId)
            ?? throw new KeyNotFoundException($"Traffic alert '{alertId}' was not found.");
        change(entity);
        try { db.SaveChanges(); }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new InvalidOperationException("Traffic alert was changed by another request.", exception);
        }
        return entity.ToDomain();
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static void ThrowIfInvalid(TrafficAlertValidationResult validation)
    {
        if (!validation.IsValid) throw new TrafficAlertValidationException(validation.Errors);
    }
}
