using Ioc.Api.Domain;
using Ioc.Api.Services;
using Ioc.Api.Security;

namespace Ioc.Api.Endpoints;

public static class TrafficAlertEndpoints
{
    public static IEndpointRouteBuilder MapTrafficAlertEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var alerts = endpoints.MapGroup("/api/traffic-alerts").RequireAuthorization(Permissions.AlertsRead);

        alerts.MapGet("/", (
            TrafficAlertStatus? status,
            TrafficAlertType? type,
            AlertSeverity? severity,
            ITrafficAlertService service) =>
            Results.Ok(service.GetAlerts(status, type, severity)));
        alerts.MapGet("/{alertId:guid}", (Guid alertId, ITrafficAlertService service) =>
            Results.Ok(EndpointResults.Require(
                service.GetAlert(alertId), $"Traffic alert '{alertId}' was not found.")));
        alerts.MapPost("/", (SaveTrafficAlertRequest request, ITrafficAlertService service) =>
        {
            var alert = service.Create(request);
            return Results.Created($"/api/traffic-alerts/{alert.Id}", alert);
        }).RequireAuthorization(Permissions.AlertsWrite);
        alerts.MapPut("/{alertId:guid}", (
            Guid alertId,
            SaveTrafficAlertRequest request,
            ITrafficAlertService service) => Results.Ok(service.Update(alertId, request))).RequireAuthorization(Permissions.AlertsWrite);
        alerts.MapPatch("/{alertId:guid}/status", (
            Guid alertId,
            ChangeTrafficAlertStatusRequest request,
            ITrafficAlertService service) => Results.Ok(service.ChangeStatus(alertId, request.Status))).RequireAuthorization(Permissions.AlertsResolve);

        return endpoints;
    }
}
