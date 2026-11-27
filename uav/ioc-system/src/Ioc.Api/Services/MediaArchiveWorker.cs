using System.Globalization;
using System.Security.Cryptography;
using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

// Completion markers are durable on the shared disk. They also recover segments completed while IOC was offline.
public sealed class MediaArchiveWorker(IDbContextFactory<IocDbContext> factory, LocalMediaStorage storage,
    MediaAssetService media, IOptions<MediaStorageOptions> options, ILogger<MediaArchiveWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WorkerEnabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await ReconcileAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError(error, "Media archive reconciliation failed; will retry"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task ReconcileAsync(CancellationToken ct)
    {
        foreach (var type in new[] { "uav", "camera" })
        {
            var directory = Path.Combine(storage.RootPath, "recordings", type);
            if (!Directory.Exists(directory)) continue;
            // Traverse only the two known source levels, and never follow symbolic links.
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var sourceDirectory in Directory.EnumerateDirectories(directory))
            {
                if (File.GetAttributes(sourceDirectory).HasFlag(FileAttributes.ReparsePoint)) continue;
                foreach (var marker in Directory.EnumerateFiles(sourceDirectory, "*.mp4.complete"))
                {
                    ct.ThrowIfCancellationRequested();
                    try { await ImportAsync(Path.GetRelativePath(storage.RootPath, marker[..^9]).Replace('\\', '/'), ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception error) { logger.LogWarning(error, "Cannot index recording {Recording}; will retry", Path.GetFileName(marker)); }
                }
            }
        }
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var expired = await db.MediaAssets.AsNoTracking().Where(m => !m.IsProtected &&
            (m.Status == MediaAssetStatus.Deleting || ((m.Status == MediaAssetStatus.Ready || m.Status == MediaAssetStatus.Missing) && m.RetentionUntil <= now)))
            .OrderBy(m => m.RetentionUntil).ThenBy(m => m.Id).Select(m => m.Id).Take(100).ToArrayAsync(ct);
        foreach (var id in expired)
        {
            try { await media.DeleteAsync(id, true, ct); }
            catch (DbUpdateConcurrencyException) { /* Protection or another delete won the race; retry next cycle. */ }
            catch (IOException error) { logger.LogWarning(error, "Cannot delete expired media {MediaId}; will retry", id); }
        }
    }

    public async Task ImportAsync(string key, CancellationToken ct)
    {
        if (!key.StartsWith("recordings/", StringComparison.Ordinal)) throw new ArgumentException("Invalid recording path.");
        var path = storage.FilePath(key);
        var marker = path + ".complete";
        if (!File.Exists(path) || !File.Exists(marker)) return;
        if (File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint) || new FileInfo(marker).Length > 128)
            throw new ArgumentException("Invalid recording completion marker.");
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await db.MediaAssets.AnyAsync(m => m.StoragePath == key, ct)) return;
        var durationText = await File.ReadAllTextAsync(marker, ct);
        if (!double.TryParse(durationText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) ||
            !double.IsFinite(duration) || duration <= 0 || duration > 86400) throw new ArgumentException("Invalid recording duration.");
        var timestamp = Path.GetFileNameWithoutExtension(path);
        timestamp = timestamp.EndsWith("_Z", StringComparison.Ordinal) ? timestamp[..^1] + "+00:00" : timestamp.Insert(timestamp.Length - 2, ":");
        if (!DateTimeOffset.TryParseExact(timestamp, "yyyy-MM-dd_HH-mm-ss-ffffff_zzz", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var start)) throw new ArgumentException("Invalid recording timestamp.");
        var parts = key.Split('/');
        var type = parts[1] == "uav" ? MediaSourceType.Uav : MediaSourceType.FixedCamera;
        var sourceId = parts[2];
        var end = start.AddSeconds(duration).ToUniversalTime();
        start = start.ToUniversalTime();
        Guid? executionId = null;
        if (type == MediaSourceType.Uav)
        {
            // Never guess an execution for a segment crossing flight boundaries.
            executionId = await db.MissionExecutions.Where(e => e.VehicleId == sourceId && e.StartedAt <= start &&
                (e.CompletedAt == null || e.CompletedAt >= end)).OrderByDescending(e => e.StartedAt).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        }
        await using var input = storage.OpenRead(key);
        var header = new byte[12];
        await input.ReadExactlyAsync(header, ct);
        if (!header.AsSpan(4, 4).SequenceEqual("ftyp"u8)) throw new ArgumentException("Recording is not MP4.");
        input.Position = 0;
        var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct));
        db.MediaAssets.Add(new MediaAssetEntity
        {
            Id = Guid.NewGuid(), FileName = Path.GetFileName(path), StoragePath = key, ContentType = "video/mp4", Kind = MediaKind.Video,
            FileSizeBytes = input.Length, Checksum = checksum, SourceType = type, SourceId = sourceId, MissionExecutionId = executionId,
            StartedAt = start, EndedAt = end, CreatedAt = DateTimeOffset.UtcNow, Status = MediaAssetStatus.Ready,
            RetentionUntil = options.Value.RecordingRetentionDays == 0 ? null : end.AddDays(options.Value.RecordingRetentionDays)
        });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Recording indexed: {SourceType}/{SourceId}, {StartedAt}, {Duration}s", type, sourceId, start, duration);
    }
}
