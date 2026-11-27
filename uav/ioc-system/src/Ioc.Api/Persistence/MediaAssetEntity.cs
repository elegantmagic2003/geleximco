using Ioc.Api.Domain;

namespace Ioc.Api.Persistence;

public sealed class MediaAssetEntity
{
    public Guid Id { get; set; }
    public required string FileName { get; set; }
    public required string StoragePath { get; set; }
    public MediaKind Kind { get; set; }
    public required string ContentType { get; set; }
    public long FileSizeBytes { get; set; }
    public string? Checksum { get; set; }
    public MediaSourceType SourceType { get; set; }
    public required string SourceId { get; set; }
    public Guid? MissionExecutionId { get; set; }
    public Guid? TrafficAlertId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RetentionUntil { get; set; }
    public bool IsProtected { get; set; }
    public MediaAssetStatus Status { get; set; }
    public uint ConcurrencyToken { get; set; }

    public MediaAsset ToDomain() => new(Id, FileName, Kind, ContentType, FileSizeBytes, Checksum, SourceType, SourceId,
        MissionExecutionId, TrafficAlertId, StartedAt, EndedAt, CreatedAt, RetentionUntil, IsProtected, Status);
}
