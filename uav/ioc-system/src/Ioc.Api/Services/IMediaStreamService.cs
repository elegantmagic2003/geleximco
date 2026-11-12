using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface IMediaStreamService
{
    Task<MediaStreamSession?> GetSessionAsync(string vehicleId, CancellationToken cancellationToken = default);
}

public sealed class MediaGatewayOptions
{
    public const string SectionName = "MediaGateway";

    public string ControlApiBaseUrl { get; init; } = "http://localhost:9997/";
    public string PublicWebRtcBaseUrl { get; init; } = "http://localhost:8889/";
    public string StreamPathPrefix { get; init; } = "uav";
}

