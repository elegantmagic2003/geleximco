using System.Collections.Concurrent;
using System.Globalization;
using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public sealed class InMemoryTrafficAlertService : ITrafficAlertService
{
    private readonly ConcurrentDictionary<Guid, TrafficAlert> _alerts = new();
    private int _codeSequence;

    public InMemoryTrafficAlertService()
    {
        SeedDemoAlerts();
    }

    public IReadOnlyCollection<TrafficAlert> GetAlerts(
        TrafficAlertStatus? status = null,
        TrafficAlertType? type = null,
        AlertSeverity? severity = null) =>
        _alerts.Values
            .Where(alert => status is null || alert.Status == status)
            .Where(alert => type is null || alert.Type == type)
            .Where(alert => severity is null || alert.Severity == severity)
            .OrderByDescending(alert => alert.DetectedAt)
            .ToArray();

    public TrafficAlert? GetAlert(Guid alertId) => _alerts.GetValueOrDefault(alertId);

    public TrafficAlertValidationResult Validate(SaveTrafficAlertRequest request)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            errors.Add("Alert title is required.");
        }
        else if (request.Title.Trim().Length > 200)
        {
            errors.Add("Alert title cannot exceed 200 characters.");
        }

        if (request.Description?.Length > 2_000)
        {
            errors.Add("Alert description cannot exceed 2000 characters.");
        }

        if (request.Latitude is < -90 or > 90 || request.Longitude is < -180 or > 180)
        {
            errors.Add("Alert coordinates are invalid.");
        }

        if (request.DetectedAt == default)
        {
            errors.Add("Detected time is required.");
        }

        if (request.SourceType != AlertSourceType.Manual && string.IsNullOrWhiteSpace(request.SourceId))
        {
            errors.Add("Source ID is required for non-manual alerts.");
        }

        return new TrafficAlertValidationResult(errors.Count == 0, errors);
    }

    public TrafficAlert Create(SaveTrafficAlertRequest request)
    {
        ThrowIfInvalid(Validate(request));
        var now = DateTimeOffset.UtcNow;
        var alert = new TrafficAlert(
            Guid.NewGuid(),
            NextCode(now),
            request.Title.Trim(),
            Normalize(request.Description),
            request.Type,
            request.Severity,
            TrafficAlertStatus.New,
            request.Latitude,
            request.Longitude,
            Normalize(request.RoadSegment),
            Normalize(request.Direction),
            Normalize(request.Lane),
            Normalize(request.KilometerMarker),
            request.SourceType,
            Normalize(request.SourceId),
            request.DetectedAt,
            now,
            now,
            null);
        _alerts[alert.Id] = alert;
        return alert;
    }

    public TrafficAlert Update(Guid alertId, SaveTrafficAlertRequest request)
    {
        ThrowIfInvalid(Validate(request));
        return UpdateExisting(alertId, current => current with
        {
            Title = request.Title.Trim(),
            Description = Normalize(request.Description),
            Type = request.Type,
            Severity = request.Severity,
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            RoadSegment = Normalize(request.RoadSegment),
            Direction = Normalize(request.Direction),
            Lane = Normalize(request.Lane),
            KilometerMarker = Normalize(request.KilometerMarker),
            SourceType = request.SourceType,
            SourceId = Normalize(request.SourceId),
            DetectedAt = request.DetectedAt,
            UpdatedAt = DateTimeOffset.UtcNow
        });
    }

    public TrafficAlert ChangeStatus(Guid alertId, TrafficAlertStatus status) =>
        UpdateExisting(alertId, current =>
        {
            var now = DateTimeOffset.UtcNow;
            var isClosed = status is TrafficAlertStatus.Resolved or TrafficAlertStatus.Dismissed;
            return current with
            {
                Status = status,
                UpdatedAt = now,
                ResolvedAt = isClosed ? now : null
            };
        });

    private TrafficAlert UpdateExisting(Guid alertId, Func<TrafficAlert, TrafficAlert> update)
    {
        while (true)
        {
            if (!_alerts.TryGetValue(alertId, out var current))
            {
                throw new KeyNotFoundException($"Traffic alert '{alertId}' was not found.");
            }

            var updated = update(current);
            if (_alerts.TryUpdate(alertId, updated, current))
            {
                return updated;
            }
        }
    }

    private string NextCode(DateTimeOffset timestamp)
    {
        var sequence = Interlocked.Increment(ref _codeSequence);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"ALT-{timestamp:yyyyMMdd}-{sequence:0000}");
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void ThrowIfInvalid(TrafficAlertValidationResult validation)
    {
        if (!validation.IsValid)
        {
            throw new TrafficAlertValidationException(validation.Errors);
        }
    }

    private void SeedDemoAlerts()
    {
        var now = DateTimeOffset.UtcNow;
        Create(new SaveTrafficAlertRequest(
            "Xe dừng bất thường trên làn đường",
            "Cảnh báo demo từ camera cố định.",
            TrafficAlertType.StoppedVehicle,
            AlertSeverity.High,
            20.99610,
            105.86820,
            "Pháp Vân - Cầu Giẽ",
            "Hướng đi Cầu Giẽ",
            "Làn 2",
            "Km 189+500",
            AlertSourceType.FixedCamera,
            "CAM-PVCG-012",
            now.AddMinutes(-8)));

        var congestion = Create(new SaveTrafficAlertRequest(
            "Ùn tắc cục bộ",
            "Cảnh báo demo phục vụ hiển thị GIS.",
            TrafficAlertType.Congestion,
            AlertSeverity.Medium,
            20.98720,
            105.85280,
            "Pháp Vân - Cầu Giẽ",
            "Hướng về Hà Nội",
            null,
            "Km 191+200",
            AlertSourceType.FixedCamera,
            "CAM-PVCG-018",
            now.AddMinutes(-21)));
        ChangeStatus(congestion.Id, TrafficAlertStatus.Acknowledged);
    }
}
