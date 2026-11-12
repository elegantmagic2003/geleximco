using System.Text.Json;
using Ioc.Api.Domain;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

public sealed class MediaMtxStreamService : IMediaStreamService
{
    private readonly HttpClient _httpClient;
    private readonly IUaGateway _uaGateway;
    private readonly MediaGatewayOptions _options;

    public MediaMtxStreamService(
        HttpClient httpClient,
        IUaGateway uaGateway,
        IOptions<MediaGatewayOptions> options)
    {
        _httpClient = httpClient;
        _uaGateway = uaGateway;
        _options = options.Value;
        _httpClient.BaseAddress = new Uri(_options.ControlApiBaseUrl, UriKind.Absolute);
        _httpClient.Timeout = TimeSpan.FromSeconds(2);
    }

    public async Task<MediaStreamSession?> GetSessionAsync(
        string vehicleId,
        CancellationToken cancellationToken = default)
    {
        var vehicle = _uaGateway.GetVehicle(vehicleId);
        if (vehicle is null)
        {
            return null;
        }

        var streamPath = $"{_options.StreamPathPrefix.Trim('/')}/{vehicle.Id}";
        var availability = await GetAvailabilityAsync(streamPath, cancellationToken);
        var webRtcBaseUrl = _options.PublicWebRtcBaseUrl.TrimEnd('/');

        return new MediaStreamSession(
            vehicle.Id,
            streamPath,
            "WHEP",
            $"{webRtcBaseUrl}/{streamPath}/whep",
            availability,
            DateTimeOffset.UtcNow);
    }

    private async Task<MediaStreamAvailability> GetAvailabilityAsync(
        string streamPath,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync("v3/paths/list", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return MediaStreamAvailability.MediaGatewayUnavailable;
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken);
            if (!document.RootElement.TryGetProperty("items", out var items))
            {
                return MediaStreamAvailability.AwaitingSource;
            }

            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var name) ||
                    !string.Equals(name.GetString(), streamPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return item.TryGetProperty("ready", out var ready) && ready.GetBoolean()
                    ? MediaStreamAvailability.Online
                    : MediaStreamAvailability.AwaitingSource;
            }

            return MediaStreamAvailability.AwaitingSource;
        }
        catch (HttpRequestException)
        {
            return MediaStreamAvailability.MediaGatewayUnavailable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return MediaStreamAvailability.MediaGatewayUnavailable;
        }
        catch (JsonException)
        {
            return MediaStreamAvailability.MediaGatewayUnavailable;
        }
    }
}

