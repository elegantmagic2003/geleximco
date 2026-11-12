using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed class DatabaseVehicleCommandStore(
    IDbContextFactory<IocDbContext> contextFactory) : IVehicleCommandStore
{
    public IReadOnlyCollection<VehicleCommand> GetCommands(string? vehicleId = null)
    {
        using var db = contextFactory.CreateDbContext();
        var query = db.VehicleCommands.AsNoTracking().AsQueryable();
        if (vehicleId is not null) query = query.Where(item => item.VehicleId == vehicleId);
        return query.OrderByDescending(item => item.CreatedAt).Take(50)
            .AsEnumerable().Select(item => item.ToDomain()).ToArray();
    }

    public VehicleCommand? GetByIdempotency(string vehicleId, string type, string idempotencyKey)
    {
        using var db = contextFactory.CreateDbContext();
        return db.VehicleCommands.AsNoTracking().SingleOrDefault(item =>
            item.VehicleId == vehicleId && item.Type == type && item.IdempotencyKey == idempotencyKey)
            ?.ToDomain();
    }

    public VehicleCommand Create(VehicleCommand command)
    {
        using var db = contextFactory.CreateDbContext();
        var entity = new VehicleCommandEntity
        {
            Id = command.Id,
            VehicleId = command.VehicleId,
            Type = command.Type,
            IdempotencyKey = command.IdempotencyKey,
            Status = command.Status,
            MissionExecutionId = command.MissionExecutionId,
            Message = command.Message,
            CreatedAt = command.CreatedAt,
            UpdatedAt = command.UpdatedAt
        };
        db.VehicleCommands.Add(entity);
        try
        {
            db.SaveChanges();
            return entity.ToDomain();
        }
        catch (DbUpdateException)
        {
            var existing = GetByIdempotency(command.VehicleId, command.Type, command.IdempotencyKey);
            if (existing is not null) return existing;
            throw;
        }
    }

    public VehicleCommand Update(VehicleCommand command)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var db = contextFactory.CreateDbContext();
            var entity = db.VehicleCommands.SingleOrDefault(item => item.Id == command.Id)
                ?? throw new KeyNotFoundException($"Vehicle command '{command.Id}' was not found.");
            entity.Status = command.Status;
            entity.Message = command.Message;
            entity.UpdatedAt = command.UpdatedAt;
            try
            {
                db.SaveChanges();
                return entity.ToDomain();
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                // Reload and reapply the newest simulator status.
            }
        }

        throw new InvalidOperationException("Vehicle command was updated concurrently. Please retry.");
    }
}
