using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Ioc.Api.Domain;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Services;

// The observation wall discovers media sources directly, independently of UAV operations and recordings.
public sealed partial class SurveillanceService(HttpClient http, IOptions<MediaGatewayOptions> options)
{
    public async Task<IReadOnlyList<SurveillanceSource>> GetSourcesAsync(CancellationToken ct)
    {
        var sources = new List<SurveillanceSource>();
        for (var page = 0; ; page++)
        {
            var endpoint = new Uri(new Uri(options.Value.ControlApiBaseUrl), $"v3/paths/list?page={page}&itemsPerPage=1000");
            var result = await http.GetFromJsonAsync<PathList>(endpoint, ct)
                ?? throw new HttpRequestException("Media gateway returned an empty response.");
            foreach (var path in result.Items)
            {
                if (!SourcePath().IsMatch(path.Name)) continue;
                sources.Add(new(path.Name, path.Name.StartsWith("uav/", StringComparison.Ordinal) ? "Uav" : "FixedCamera",
                    $"{options.Value.PublicWebRtcBaseUrl.TrimEnd('/')}/{path.Name}/whep", path.Ready));
            }
            if (page + 1 >= result.PageCount) break;
        }
        return sources.DistinctBy(s => s.Id).OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();
    }

    [GeneratedRegex(@"^(uav|camera)/[A-Za-z0-9_-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex SourcePath();

    private sealed record PathList(int PageCount, PathItem[] Items);
    private sealed record PathItem(string Name, bool Ready);
}
