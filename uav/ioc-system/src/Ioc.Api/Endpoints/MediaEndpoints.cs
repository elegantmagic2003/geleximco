using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Ioc.Api.Security;
using Ioc.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace Ioc.Api.Endpoints;

public static class MediaEndpoints
{
    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/media").RequireAuthorization(Permissions.MediaRead);
        group.MapGet("/sources", async (IocDbContext db, CancellationToken ct) => Results.Ok(await db.MediaAssets.AsNoTracking()
            .Where(m => m.StoragePath.StartsWith("recordings/") && m.Status != MediaAssetStatus.Deleted)
            .Select(m => new { m.SourceType, m.SourceId }).Distinct().OrderBy(m => m.SourceType).ThenBy(m => m.SourceId).ToArrayAsync(ct)));
        group.MapGet("/timeline", async (MediaSourceType sourceType, string sourceId, DateTimeOffset from, DateTimeOffset to,
            IocDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(sourceId) || from >= to || to - from > TimeSpan.FromDays(1))
                throw new ArgumentException("Choose a camera and a time range of at most 24 hours.");
            var start = from.ToUniversalTime(); var end = to.ToUniversalTime();
            var recordings = await db.MediaAssets.AsNoTracking().Where(m => m.StoragePath.StartsWith("recordings/") &&
                m.Status == MediaAssetStatus.Ready && m.SourceType == sourceType && m.SourceId == sourceId &&
                (m.EndedAt ?? m.StartedAt) >= start && m.StartedAt <= end).OrderBy(m => m.StartedAt).Take(2001).ToArrayAsync(ct);
            if (recordings.Length > 2000) throw new ArgumentException("Too many recording segments; choose a narrower time range.");
            return Results.Ok(recordings.Select(m => m.ToDomain()));
        });
        group.MapGet("/", async (MediaSourceType? sourceType, string? sourceId, Guid? executionId, Guid? alertId,
            DateTimeOffset? from, DateTimeOffset? to, int? offset, IocDbContext db, CancellationToken ct) =>
        {
            if (from > to || offset is < 0 or > 1000000) throw new ArgumentException("Invalid media filter.");
            var query = db.MediaAssets.AsNoTracking().Where(m => m.StoragePath.StartsWith("recordings/") && m.Status != MediaAssetStatus.Deleted);
            if (sourceType.HasValue) query = query.Where(m => m.SourceType == sourceType);
            if (!string.IsNullOrWhiteSpace(sourceId)) query = query.Where(m => m.SourceId == sourceId);
            if (executionId.HasValue) query = query.Where(m => m.MissionExecutionId == executionId);
            if (alertId.HasValue) query = query.Where(m => m.TrafficAlertId == alertId);
            if (from.HasValue) { var start = from.Value.ToUniversalTime(); query = query.Where(m => (m.EndedAt ?? m.StartedAt) >= start); }
            if (to.HasValue) { var end = to.Value.ToUniversalTime(); query = query.Where(m => m.StartedAt <= end); }
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(m => m.StartedAt).ThenBy(m => m.Id).Skip(offset ?? 0).Take(100).ToArrayAsync(ct);
            return Results.Ok(new { total, items = items.Select(m => m.ToDomain()) });
        });
        group.MapGet("/{id:guid}", async (Guid id, MediaAssetService media, CancellationToken ct) => Results.Ok((await media.GetAsync(id, ct)).ToDomain()));
        group.MapGet("/{id:guid}/content", async (Guid id, bool? download, HttpContext context, MediaAssetService media,
            LocalMediaStorage storage, IDbContextFactory<IocDbContext> factory, CancellationToken ct) =>
        {
            var asset = await media.GetAsync(id, ct);
            if (asset.Status != MediaAssetStatus.Ready) return Results.Conflict(new { detail = "Media file is not available.", status = asset.Status.ToString() });
            FileStream file;
            try { file = storage.OpenRead(asset.StoragePath); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                await using var db = await factory.CreateDbContextAsync(ct);
                await db.MediaAssets.Where(m => m.Id == id && m.StoragePath.StartsWith("recordings/") && m.Status == MediaAssetStatus.Ready)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MediaAssetStatus.Missing), ct);
                return Results.NotFound(new { detail = "Media file is missing from storage." });
            }
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(file, asset.ContentType, download == true ? asset.FileName : null,
                lastModified: asset.CreatedAt, entityTag: asset.Checksum is null ? null : new EntityTagHeaderValue($"\"{asset.Checksum}\""), enableRangeProcessing: true);
        });
        group.MapPut("/{id:guid}/links", async (Guid id, MediaLinksRequest request, MediaAssetService media, CancellationToken ct) =>
            Results.Ok(await media.SetLinksAsync(id, request, ct))).RequireAuthorization(Permissions.MediaWrite);
        group.MapPut("/{id:guid}/protection", async (Guid id, MediaProtectionRequest request, MediaAssetService media, CancellationToken ct) =>
            Results.Ok(await media.ProtectAsync(id, request.IsProtected, ct))).RequireAuthorization(Permissions.MediaManage);
        group.MapDelete("/{id:guid}", async (Guid id, MediaAssetService media, CancellationToken ct) =>
        {
            await media.DeleteAsync(id, false, ct);
            return Results.NoContent();
        }).RequireAuthorization(Permissions.MediaManage);
        app.MapGet("/api/admin/media-storage", async (LocalMediaStorage storage, IocDbContext db, CancellationToken ct) => Results.Ok(new
        {
            storage.RootPath, availableBytes = storage.AvailableBytes,
            storedBytes = await db.MediaAssets.Where(m => m.StoragePath.StartsWith("recordings/") && m.Status == MediaAssetStatus.Ready).SumAsync(m => m.FileSizeBytes, ct),
            readyAssets = await db.MediaAssets.CountAsync(m => m.StoragePath.StartsWith("recordings/") && m.Status == MediaAssetStatus.Ready, ct),
            incompleteAssets = await db.MediaAssets.CountAsync(m => m.StoragePath.StartsWith("recordings/") && m.Status != MediaAssetStatus.Ready && m.Status != MediaAssetStatus.Deleted, ct)
        })).RequireAuthorization(Permissions.SystemManage);
        return app;
    }

}
