using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ioc.Api.Domain;
using Ioc.Api.Persistence;
using Ioc.Api.Security;
using Ioc.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Tests;

[Collection("Identity database")]
public sealed class MediaArchiveTests
{
    private const string Password = "Test-Only_Admin!42";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Theory]
    [InlineData("../secret.mp4")]
    [InlineData("objects/../../secret.png")]
    [InlineData("objects/2026/11/0123456789abcdef0123456789abcdef.png")]
    [InlineData("recordings/uav/../2026-11-23_01-02-03-123456_+0000.mp4")]
    [InlineData("C:/secret.mp4")]
    public void Storage_rejects_paths_outside_the_generated_key_formats(string key)
    {
        var storage = new LocalMediaStorage(Options.Create(new MediaStorageOptions()));
        Assert.Throws<ArgumentException>(() => storage.FilePath(key));
    }

    [PostgisFact]
    public async Task Archive_serves_camera_recordings_and_enforces_links_ranges_protection_and_permissions()
    {
        var root = Scratch();
        try
        {
            await using var app = new TestApp(root);
            using var anonymous = app.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/media")).StatusCode);
            using var admin = await Admin(app);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IocDbContext>();
            var mission = await CreateMissionAsync(db);
            var execution = new MissionExecutionEntity { Id = Guid.NewGuid(), MissionDefinitionId = mission.Id, VehicleId = mission.VehicleId,
                HomeDockId = mission.HomeDockId, Status = MissionExecutionStatus.Completed, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.MissionExecutions.Add(execution); await db.SaveChangesAsync();
            var factory = app.Services.GetRequiredService<IDbContextFactory<IocDbContext>>();
            var storage = app.Services.GetRequiredService<LocalMediaStorage>();
            var worker = new MediaArchiveWorker(factory, storage, app.Services.GetRequiredService<MediaAssetService>(),
                Options.Create(new MediaStorageOptions()), NullLogger<MediaArchiveWorker>.Instance);
            var at = DateTimeOffset.UtcNow;
            var key = $"recordings/uav/Q20N-01/{at:yyyy-MM-dd_HH-mm-ss-ffffff}_Z.mp4";
            var path = storage.FilePath(key); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = new byte[32]; "ftyp"u8.CopyTo(bytes.AsSpan(4));
            await File.WriteAllBytesAsync(path, bytes); await File.WriteAllTextAsync(path + ".complete", "30");
            await worker.ImportAsync(key, default);
            var storedId = await db.MediaAssets.Where(m => m.StoragePath == key).Select(m => m.Id).SingleAsync();
            var linked = await Send(admin, $"/api/media/{storedId}/links", JsonContent.Create(new MediaLinksRequest(execution.Id)), HttpMethod.Put);
            Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
            var asset = (await linked.Content.ReadFromJsonAsync<MediaAsset>(Json))!;
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), asset.Checksum);
            Assert.Equal(execution.Id, asset.MissionExecutionId);
            Assert.Null(asset.TrafficAlertId);
            var routes = app.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
                .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>();
            Assert.DoesNotContain(routes, e => (e.RoutePattern.RawText?.StartsWith("/api/media") ?? false) &&
                (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains("POST") ?? false));
            using var arbitraryFile = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "arbitrary.mp4" } };
            var rejected = await Send(admin, "/api/media", arbitraryFile);
            Assert.False(rejected.IsSuccessStatusCode); // Even Admin has no upload path.
            var contentPath = $"/api/media/{asset.Id}/content";
            Assert.Equal(bytes, await admin.GetByteArrayAsync(contentPath));
            Assert.False(await db.AuditEvents.AnyAsync(e => e.Path == contentPath)); // Playback and its range requests are routine reads.
            using var range = new HttpRequestMessage(HttpMethod.Get, contentPath + "?download=true"); range.Headers.Range = new RangeHeaderValue(0, 11);
            var partial = await admin.SendAsync(range);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(bytes[..12], await partial.Content.ReadAsByteArrayAsync());
            Assert.Equal("bytes 0-11/" + bytes.Length, partial.Content.Headers.ContentRange!.ToString());
            Assert.Contains(asset.FileName, (await admin.GetAsync(contentPath + "?download=true")).Content.Headers.ContentDisposition!.ToString());
            var listed = await admin.GetFromJsonAsync<Archive>($"/api/media?executionId={execution.Id}", Json);
            Assert.Single(listed!.Items); Assert.Equal(asset.Id, listed.Items[0].Id);
            Assert.Equal(HttpStatusCode.BadRequest, (await Send(admin, $"/api/media/{asset.Id}/links", JsonContent.Create(new MediaLinksRequest(Guid.NewGuid())), HttpMethod.Put)).StatusCode);

            // A read-only group can replay recordings but cannot relink, protect, or delete.
            var name = "media-viewer-" + Guid.NewGuid().ToString("N")[..8];
            Assert.Equal(HttpStatusCode.Created, (await Send(admin, "/api/admin/group-permissions", JsonContent.Create(new { name, permissions = new[] { Permissions.MediaRead } }))).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await Send(admin, "/api/admin/accounts", JsonContent.Create(new { userName = name, displayName = name, password = Password, groups = new[] { name } }))).StatusCode);
            using var viewer = app.CreateClient(); await Login(viewer, name);
            Assert.Equal(bytes, await viewer.GetByteArrayAsync(contentPath));
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(viewer, $"/api/media/{asset.Id}/links", JsonContent.Create(new MediaLinksRequest(null)), HttpMethod.Put)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(viewer, $"/api/media/{asset.Id}/protection", JsonContent.Create(new MediaProtectionRequest(true)), HttpMethod.Put)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(viewer, $"/api/media/{asset.Id}", null, HttpMethod.Delete)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/admin/media-storage")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Send(admin, $"/api/media/{asset.Id}/protection", JsonContent.Create(new MediaProtectionRequest(true)), HttpMethod.Put)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Send(admin, $"/api/media/{asset.Id}", null, HttpMethod.Delete)).StatusCode);
            Assert.Equal(bytes, await admin.GetByteArrayAsync(contentPath));

            // Deleting an execution leaves its media intact and clears only the relationship.
            db.MissionExecutions.Remove(execution); await db.SaveChangesAsync();
            Assert.Null((await admin.GetFromJsonAsync<MediaAsset>($"/api/media/{asset.Id}", Json))!.MissionExecutionId);
            Assert.Equal(HttpStatusCode.OK, (await Send(admin, $"/api/media/{asset.Id}/protection", JsonContent.Create(new MediaProtectionRequest(false)), HttpMethod.Put)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Send(admin, $"/api/media/{asset.Id}", null, HttpMethod.Delete)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(contentPath)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(contentPath)).StatusCode);
            var stored = await db.MediaAssets.AsNoTracking().SingleAsync(m => m.Id == asset.Id);
            Assert.Equal(MediaAssetStatus.Deleted, stored.Status);
            Assert.False(File.Exists(app.Services.GetRequiredService<LocalMediaStorage>().FilePath(stored.StoragePath)));
            Assert.True(await db.AuditEvents.AnyAsync(e => e.Path == contentPath && e.Method == "GET" && e.StatusCode == 206));

        }
        finally { RemoveScratch(root); }
    }

    [PostgisFact]
    public async Task Completed_segments_are_indexed_once_and_retention_preserves_protected_files()
    {
        var root = Scratch();
        try
        {
            await using var app = new TestApp(root);
            using var admin = await Admin(app);
            var factory = app.Services.GetRequiredService<IDbContextFactory<IocDbContext>>();
            var storage = app.Services.GetRequiredService<LocalMediaStorage>();
            var media = app.Services.GetRequiredService<MediaAssetService>();
            var worker = new MediaArchiveWorker(factory, storage, media, Options.Create(new MediaStorageOptions { RecordingRetentionDays = 7 }), NullLogger<MediaArchiveWorker>.Instance);
            var source = "TEST-" + Guid.NewGuid().ToString("N")[..8];
            var key = $"recordings/camera/{source}/2026-11-01_01-02-03-123456_Z.mp4";
            var path = storage.FilePath(key); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Small MP4 header fixture; decoding is exercised with a real recording in the browser check.
            var bytes = new byte[32]; "ftyp"u8.CopyTo(bytes.AsSpan(4)); await File.WriteAllBytesAsync(path, bytes);
            await worker.ImportAsync(key, default);
            await using var db = await factory.CreateDbContextAsync();
            Assert.False(await db.MediaAssets.AnyAsync(m => m.StoragePath == key)); // In-progress files are not indexed.
            await File.WriteAllTextAsync(path + ".complete", "30.25\n");
            await worker.ImportAsync(key, default); await worker.ImportAsync(key, default);
            var asset = Assert.Single(await db.MediaAssets.AsNoTracking().Where(m => m.StoragePath == key).ToArrayAsync());
            Assert.Equal(30.25, (asset.EndedAt!.Value - asset.StartedAt).TotalSeconds);
            Assert.Equal(asset.EndedAt.Value.AddDays(7), asset.RetentionUntil);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), asset.Checksum);
            await media.ProtectAsync(asset.Id, true, default);
            await worker.ReconcileAsync(default); Assert.True(File.Exists(path));
            await media.ProtectAsync(asset.Id, false, default);
            await worker.ReconcileAsync(default); Assert.False(File.Exists(path)); Assert.False(File.Exists(path + ".complete"));
            Assert.Equal(MediaAssetStatus.Deleted, (await db.MediaAssets.AsNoTracking().SingleAsync(m => m.Id == asset.Id)).Status);
            await File.WriteAllBytesAsync(path, bytes); await File.WriteAllTextAsync(path + ".complete", "30.25");
            await worker.ImportAsync(key, default);
            Assert.Equal(1, await db.MediaAssets.CountAsync(m => m.StoragePath == key)); // A tombstone prevents deleted files being reimported.
        }
        finally { RemoveScratch(root); }
    }

    [PostgisFact]
    public async Task Automatic_flight_link_requires_the_whole_segment_to_be_inside_the_execution()
    {
        var root = Scratch();
        try
        {
            await using var app = new TestApp(root);
            var factory = app.Services.GetRequiredService<IDbContextFactory<IocDbContext>>();
            var storage = app.Services.GetRequiredService<LocalMediaStorage>();
            var worker = new MediaArchiveWorker(factory, storage, app.Services.GetRequiredService<MediaAssetService>(),
                Options.Create(new MediaStorageOptions()), NullLogger<MediaArchiveWorker>.Instance);
            await using var db = await factory.CreateDbContextAsync();
            var mission = await CreateMissionAsync(db);
            var start = new DateTimeOffset(2020, 1, 1, 1, 0, 0, TimeSpan.Zero).AddTicks(Random.Shared.Next(0, 1000000) * 10L);
            var execution = new MissionExecutionEntity { Id = Guid.NewGuid(), MissionDefinitionId = mission.Id, VehicleId = mission.VehicleId,
                HomeDockId = mission.HomeDockId, Status = MissionExecutionStatus.Completed, CreatedAt = start, UpdatedAt = start.AddMinutes(5),
                StartedAt = start, CompletedAt = start.AddMinutes(5) };
            db.MissionExecutions.Add(execution); await db.SaveChangesAsync();
            async Task<MediaAssetEntity> Segment(DateTimeOffset at)
            {
                var key = $"recordings/uav/Q20N-01/{at:yyyy-MM-dd_HH-mm-ss-ffffff}_Z.mp4";
                var path = storage.FilePath(key); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var bytes = new byte[32]; "ftyp"u8.CopyTo(bytes.AsSpan(4));
                await File.WriteAllBytesAsync(path, bytes); await File.WriteAllTextAsync(path + ".complete", "30");
                await worker.ImportAsync(key, default);
                return await db.MediaAssets.AsNoTracking().SingleAsync(m => m.StoragePath == key);
            }
            Assert.Equal(execution.Id, (await Segment(start.AddMinutes(2))).MissionExecutionId);
            Assert.Null((await Segment(start.AddMinutes(5).AddSeconds(-10))).MissionExecutionId);
            db.MissionExecutions.Remove(execution); await db.SaveChangesAsync();
        }
        finally { RemoveScratch(root); }
    }

    [PostgisFact]
    public async Task Camera_timeline_includes_the_whole_day_beyond_the_list_page()
    {
        var root = Scratch();
        try
        {
            await using var app = new TestApp(root);
            using var admin = await Admin(app);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IocDbContext>();
            var source = "DAY-" + Guid.NewGuid().ToString("N")[..8];
            var day = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);
            for (var index = 0; index < 288; index++)
            {
                var at = day.AddMinutes(index * 5);
                db.MediaAssets.Add(new MediaAssetEntity
                {
                    Id = Guid.NewGuid(), FileName = $"{at:HH-mm}.mp4", StoragePath = $"recordings/camera/{source}/{at:yyyy-MM-dd_HH-mm-ss-ffffff}_Z.mp4",
                    SourceType = MediaSourceType.FixedCamera, SourceId = source, Kind = MediaKind.Video, ContentType = "video/mp4",
                    StartedAt = at, EndedAt = at.AddMinutes(5), CreatedAt = at, Status = MediaAssetStatus.Ready
                });
            }
            await db.SaveChangesAsync();
            var list = (await admin.GetFromJsonAsync<Archive>($"/api/media?sourceId={source}", Json))!;
            Assert.Equal(288, list.Total); Assert.Equal(100, list.Items.Length);
            var timeline = (await admin.GetFromJsonAsync<MediaAsset[]>($"/api/media/timeline?sourceType=FixedCamera&sourceId={source}&from=2026-11-23T00:00:00Z&to=2026-11-23T23:59:59.999Z", Json))!;
            Assert.Equal(288, timeline.Length);
            Assert.Equal(day, timeline[0].StartedAt); Assert.Equal(day.AddDays(1), timeline[^1].EndedAt);
            Assert.All(timeline, item => Assert.Null(item.TrafficAlertId));
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/media/timeline?sourceType=FixedCamera&sourceId={source}&from=2026-11-20T00:00:00Z&to=2026-11-23T23:59:59Z")).StatusCode);
        }
        finally { RemoveScratch(root); }
    }

    private static async Task<MissionDefinitionEntity> CreateMissionAsync(IocDbContext db)
    {
        var mission = new MissionDefinitionEntity
        {
            Id = Guid.NewGuid(), Name = "Media test", VehicleId = "Q20N-01", HomeDockId = "Q20-DOCK-01",
            Version = 1, Status = MissionDefinitionStatus.Draft, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        db.MissionDefinitions.Add(mission);
        await db.SaveChangesAsync();
        return mission;
    }

    private static async Task<HttpClient> Admin(TestApp app)
    {
        const string name = "auth-test-admin";
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IocAccount>>();
        if (await users.FindByNameAsync(name) is null)
        {
            var user = new IocAccount { Id = Guid.NewGuid(), UserName = name, DisplayName = name };
            IocAuthentication.Ensure(await users.CreateAsync(user, Password));
            IocAuthentication.Ensure(await users.AddToRoleAsync(user, "Admin"));
        }
        var client = app.CreateClient(); await Login(client, name); return client;
    }
    private static async Task Login(HttpClient client, string name)
    {
        var response = await Send(client, "/api/auth/login", JsonContent.Create(new { userName = name, password = Password }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
    private static async Task<HttpResponseMessage> Send(HttpClient client, string path, HttpContent? body, HttpMethod? method = null)
    {
        var csrf = (await client.GetFromJsonAsync<Csrf>("/api/auth/csrf"))!;
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path) { Content = body };
        request.Headers.Add("X-CSRF-TOKEN", csrf.Token); return await client.SendAsync(request);
    }
    private sealed record Csrf(string Token);
    private sealed record Archive(int Total, MediaAsset[] Items);
    private static string Scratch() => Path.Combine(Path.GetTempPath(), "ioc-media-tests", Guid.NewGuid().ToString("N"));
    private static void RemoveScratch(string root)
    {
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ioc-media-tests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(root).StartsWith(parent, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
    private sealed class TestApp(string root) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            var connection = Environment.GetEnvironmentVariable("IOC_TEST_DATABASE")!;
            if (!(new Npgsql.NpgsqlConnectionStringBuilder(connection).Database ?? "").Contains("_e2e_", StringComparison.Ordinal)) throw new InvalidOperationException("Use a disposable _e2e_ database.");
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IocDbContext>(); services.RemoveAll<IDbContextFactory<IocDbContext>>();
                services.RemoveAll<DbContextOptions<IocDbContext>>(); services.RemoveAll<IDbContextOptionsConfiguration<IocDbContext>>();
                services.AddDbContextFactory<IocDbContext>(o => o.UseNpgsql(connection, p => p.UseNetTopologySuite()));
            });
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IocDatabase"] = connection, ["BuildingData:SyncEnabled"] = "false",
                ["BootstrapAdmin:UserName"] = "auth-test-admin", ["BootstrapAdmin:Password"] = Password,
                ["MediaStorage:RootPath"] = root, ["MediaStorage:WorkerEnabled"] = "false",
                ["Serilog:MinimumLevel:Default"] = "Fatal", ["Serilog:WriteTo:1:Args:bufferBaseFilename"] = Path.Combine(Path.GetTempPath(), "ioc-media-test-buffer"),
                ["Serilog:WriteTo:2:Args:path"] = Path.Combine(Path.GetTempPath(), "ioc-media-tests-.clef")
            }));
        }
    }
}
