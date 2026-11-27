using System.Net;
using System.Text;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Ioc.Api.Endpoints;
using Ioc.Api.Security;
using Ioc.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

public sealed class SurveillanceTests
{
    [Fact]
    public async Task Observation_requires_camera_permission_without_device_permission_or_database_services()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(Permissions.Configure);
        builder.Services.AddSingleton(Create((_, _) => Task.FromResult(Json("""{"pageCount":0,"items":[]}"""))));
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.MapSurveillanceEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/surveillance/sources")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Permission", Permissions.DevicesRead);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/surveillance/sources")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Permission");
        client.DefaultRequestHeaders.Add("X-Test-Permission", Permissions.CameraRead);
        var response = await client.GetAsync("/api/surveillance/sources");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Discovery_keeps_camera_and_uav_sources_separate_and_rejects_other_paths()
    {
        var service = Create((_, _) => Task.FromResult(Json("""
            {"pageCount":1,"items":[
                {"name":"camera/SAME-ID","ready":true},
                {"name":"uav/SAME-ID","ready":false},
                {"name":"private/secret","ready":true},
                {"name":"camera/../admin","ready":true},
                {"name":"camera/foo?token=secret","ready":true}
            ]}
            """)));
        var sources = await service.GetSourcesAsync(CancellationToken.None);
        Assert.Equal(2, sources.Count);
        Assert.Equal("camera/SAME-ID", sources[0].Id);
        Assert.Equal("FixedCamera", sources[0].SourceType);
        Assert.True(sources[0].Ready);
        Assert.Equal("http://localhost:8889/camera/SAME-ID/whep", sources[0].WhepEndpoint);
        Assert.Equal("uav/SAME-ID", sources[1].Id);
        Assert.Equal("Uav", sources[1].SourceType);
        Assert.False(sources[1].Ready);
    }

    [Fact]
    public async Task Discovery_reads_every_page_and_removes_duplicate_paths()
    {
        var requests = new List<string>();
        var service = Create((request, _) =>
        {
            requests.Add(request.RequestUri!.Query);
            return Task.FromResult(Json(requests.Count == 1
                ? """{"pageCount":2,"items":[{"name":"camera/CAM-1","ready":true}]}"""
                : """{"pageCount":2,"items":[{"name":"camera/CAM-1","ready":true},{"name":"uav/UAV-2","ready":true}]}"""));
        });
        Assert.Equal(2, (await service.GetSourcesAsync(CancellationToken.None)).Count);
        Assert.Equal(new[] { "?page=0&itemsPerPage=1000", "?page=1&itemsPerPage=1000" }, requests);
    }

    [Fact]
    public async Task Unreachable_gateway_is_not_reported_as_an_empty_camera_list()
    {
        var service = Create((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsAsync<HttpRequestException>(() => service.GetSourcesAsync(CancellationToken.None));
    }

    private static SurveillanceService Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new HttpClient(new Handler(send)), Options.Create(new MediaGatewayOptions()));

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var permission = Request.Headers["X-Test-Permission"].ToString();
            if (permission.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(Permissions.Claim, permission)], "test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "test")));
        }
    }
}
