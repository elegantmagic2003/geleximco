using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface IVehicleCommandStore
{
    IReadOnlyCollection<VehicleCommand> GetCommands(string? vehicleId = null);
    VehicleCommand? GetByIdempotency(string vehicleId, string type, string idempotencyKey);
    VehicleCommand Create(VehicleCommand command);
    VehicleCommand Update(VehicleCommand command);
}
