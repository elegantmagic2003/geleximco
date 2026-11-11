using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface ITrafficAlertService
{
    IReadOnlyCollection<TrafficAlert> GetAlerts(
        TrafficAlertStatus? status = null,
        TrafficAlertType? type = null,
        AlertSeverity? severity = null);
    TrafficAlert? GetAlert(Guid alertId);
    TrafficAlertValidationResult Validate(SaveTrafficAlertRequest request);
    TrafficAlert Create(SaveTrafficAlertRequest request);
    TrafficAlert Update(Guid alertId, SaveTrafficAlertRequest request);
    TrafficAlert ChangeStatus(Guid alertId, TrafficAlertStatus status);
}
