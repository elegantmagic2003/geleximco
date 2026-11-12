using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface IMissionStartService
{
    Task<StartMissionResult> StartAsync(
        string vehicleId,
        string? idempotencyKey,
        CancellationToken cancellationToken = default);
}
