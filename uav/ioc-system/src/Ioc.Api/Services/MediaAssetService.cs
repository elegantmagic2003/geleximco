using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Services;

public sealed class MediaAssetService(IDbContextFactory<IocDbContext> factory, LocalMediaStorage storage,
    ILogger<MediaAssetService> logger)
{
    public async Task<MediaAssetEntity> GetAsync(Guid id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.MediaAssets.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id && m.StoragePath.StartsWith("recordings/") && m.Status != MediaAssetStatus.Deleted, ct)
            ?? throw new KeyNotFoundException("Media not found.");
    }

    public async Task ValidateLinksAsync(IocDbContext db, MediaSourceType sourceType, string sourceId,
        Guid? executionId, CancellationToken ct)
    {
        if (sourceType == MediaSourceType.Uav && !await db.Vehicles.AnyAsync(v => v.Id == sourceId, ct))
            throw new ArgumentException("UAV does not exist.");
        if (executionId is { } id)
        {
            var execution = await db.MissionExecutions.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct)
                ?? throw new ArgumentException("Mission execution does not exist.");
            if (sourceType != MediaSourceType.Uav || execution.VehicleId != sourceId)
                throw new ArgumentException("Media source must match the execution UAV.");
        }
    }

    public async Task<MediaAsset> SetLinksAsync(Guid id, MediaLinksRequest request, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var asset = await db.MediaAssets.SingleOrDefaultAsync(m => m.Id == id && m.StoragePath.StartsWith("recordings/") && m.Status != MediaAssetStatus.Deleted, ct)
            ?? throw new KeyNotFoundException("Media not found.");
        if (asset.Status == MediaAssetStatus.Deleting) throw new InvalidOperationException("Media is being processed.");
        await ValidateLinksAsync(db, asset.SourceType, asset.SourceId, request.MissionExecutionId, ct);
        asset.MissionExecutionId = request.MissionExecutionId;
        await db.SaveChangesAsync(ct);
        return asset.ToDomain();
    }

    public async Task<MediaAsset> ProtectAsync(Guid id, bool isProtected, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var asset = await db.MediaAssets.SingleOrDefaultAsync(m => m.Id == id && m.StoragePath.StartsWith("recordings/") && m.Status != MediaAssetStatus.Deleted, ct)
            ?? throw new KeyNotFoundException("Media not found.");
        if (asset.Status == MediaAssetStatus.Deleting) throw new InvalidOperationException("Media is being processed.");
        asset.IsProtected = isProtected;
        await db.SaveChangesAsync(ct);
        return asset.ToDomain();
    }

    public async Task DeleteAsync(Guid id, bool expiredOnly, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // Claim deletion in the DB before touching files. xmin prevents a concurrent protection change being overwritten.
        var asset = await db.MediaAssets.SingleOrDefaultAsync(m => m.Id == id && m.StoragePath.StartsWith("recordings/"), ct) ?? throw new KeyNotFoundException("Media not found.");
        if (asset.Status == MediaAssetStatus.Deleted) return;
        if (asset.IsProtected)
        {
            if (expiredOnly) return;
            throw new InvalidOperationException("Unprotect this media before deleting it.");
        }
        if (expiredOnly && asset.Status != MediaAssetStatus.Deleting && (asset.RetentionUntil is null || asset.RetentionUntil > DateTimeOffset.UtcNow)) return;
        asset.Status = MediaAssetStatus.Deleting;
        await db.SaveChangesAsync(ct);
        storage.Delete(asset.StoragePath);
        asset.Status = MediaAssetStatus.Deleted;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Media {MediaId} deleted; automatic retention: {Automatic}", id, expiredOnly);
    }
}
