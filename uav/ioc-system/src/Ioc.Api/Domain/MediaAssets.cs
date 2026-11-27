namespace Ioc.Api.Domain;

public enum MediaSourceType { Uav, FixedCamera }
public enum MediaKind { Image, Video }
public enum MediaAssetStatus { Ready, Deleting, Deleted, Missing }

public sealed class MediaStorageOptions
{
    public const string SectionName = "MediaStorage";
    public string RootPath { get; set; } = "../../infrastructure/media";
    public int RecordingRetentionDays { get; set; } = 7;
    public bool WorkerEnabled { get; set; } = true;
}

public sealed record MediaAsset(Guid Id, string FileName, MediaKind Kind, string ContentType, long FileSizeBytes,
    string? Checksum, MediaSourceType SourceType, string SourceId, Guid? MissionExecutionId, Guid? TrafficAlertId,
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt, DateTimeOffset CreatedAt, DateTimeOffset? RetentionUntil,
    bool IsProtected, MediaAssetStatus Status);
public sealed record MediaLinksRequest(Guid? MissionExecutionId);
public sealed record MediaProtectionRequest(bool IsProtected);
