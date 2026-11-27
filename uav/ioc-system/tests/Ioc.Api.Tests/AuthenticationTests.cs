using System.Net;
using System.Net.Http.Json;
using Ioc.Api.Persistence;
using Ioc.Api.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace Ioc.Api.Tests;

[Collection("Identity database")]
public sealed class AuthenticationTests
{
    private const string Password = "Test-Only_Admin!42";

    [PostgisFact]
    public async Task Rejected_external_requests_and_routine_reads_do_not_create_audit_rows()
    {
        await using var app = new TestApp();
        using var admin = app.CreateClient();
        await Login(admin, "auth-test-admin");
        var name = "audit-viewer-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(HttpStatusCode.Created, (await Send(admin, "/api/admin/accounts", new
        {
            userName = name, displayName = name, password = Password, groups = new[] { "Viewer" }
        })).StatusCode);
        using var viewer = app.CreateClient();
        await Login(viewer, name);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IocDbContext>();
        var count = await db.AuditEvents.CountAsync();
        using var anonymous = app.CreateClient();
        for (var i = 0; i < 20; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/vehicles/Q20N-01/commands", new { type = "LAND" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(viewer, "/api/admin/accounts", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dev/simulator/reset", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/media")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/vehicles/Q20N-01/commands/available")).StatusCode);
        await Send(admin, "/api/missions/validate", new { name = "Check only", vehicleId = "Q20N-01", type = "Patrol", waypoints = Array.Empty<object>() });
        await Send(admin, "/api/vehicles/Q20N-03/missions/preflight", new { });
        var rateLimited = false;
        for (var i = 0; i < 20; i++)
        {
            var response = await Send(anonymous, "/api/auth/login", new { userName = "missing-audit-user", password = "wrong" });
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests);
            rateLimited |= response.StatusCode == HttpStatusCode.TooManyRequests;
        }
        Assert.True(rateLimited);
        Assert.Equal(count, await db.AuditEvents.CountAsync());
    }

    [PostgisFact]
    public async Task Audit_records_the_final_status_of_handled_exceptions()
    {
        await using var app = new TestApp();
        using var admin = app.CreateClient();
        await Login(admin, "auth-test-admin");
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IocDbContext>();
        foreach (var test in new[]
        {
            (Vehicle: "Q20N-01", Type: "HOLD", Status: HttpStatusCode.BadRequest),
            (Vehicle: "missing-" + Guid.NewGuid(), Type: "TAKEOFF", Status: HttpStatusCode.NotFound)
        })
        {
            var response = await Send(admin, $"/api/vehicles/{test.Vehicle}/commands",
                new { type = test.Type, idempotencyKey = Guid.NewGuid().ToString() });
            Assert.Equal(test.Status, response.StatusCode);
            var traceId = response.Headers.GetValues("X-Trace-Id").Single();
            Assert.True(await db.AuditEvents.AnyAsync(e => e.TraceId == traceId && e.StatusCode == (int)test.Status));
        }
    }

    [PostgisFact]
    public async Task Admin_access_multiple_groups_revocation_csrf_and_audit_are_enforced_by_the_api()
    {
        await using var app = new TestApp();
        using var admin = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/health")).StatusCode);
        foreach (var path in new[] { "/api/vehicles", "/api/docks", "/api/missions", "/api/commands", "/api/gis/buildings", "/api/admin/accounts" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.PostAsync("/hubs/telemetry/negotiate?negotiateVersion=1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/auth/login", new { userName = "auth-test-admin", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(admin, "/api/auth/login", new { userName = "auth-test-admin", password = "wrong-password" })).StatusCode);
        await Login(admin, "auth-test-admin");
        Assert.Equal(Permissions.All.Order(), (await admin.GetFromJsonAsync<AccountView>("/api/auth/me"))!.Permissions.Order());
        foreach (var path in new[] { "/api/vehicles", "/api/docks", "/api/missions", "/api/commands", "/api/gis/buildings", "/api/admin/accounts" })
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/hubs/telemetry/negotiate?negotiateVersion=1", null)).StatusCode);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync("TestObserver")) Assert.True((await roles.CreateAsync(new("TestObserver") { Id = Guid.NewGuid() })).Succeeded);
        }
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var name = "observer-" + suffix;
        var created = await Send(admin, "/api/admin/accounts", new { userName = name, displayName = "Observer", password = Password, groups = new[] { "Viewer", "TestObserver" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var second = (await created.Content.ReadFromJsonAsync<AccountView>())!;
        Assert.Equal(new[] { "TestObserver", "Viewer" }, second.Groups);
        using var secondSession = app.CreateClient();
        await Login(secondSession, name);
        Assert.Equal(HttpStatusCode.OK, (await secondSession.GetAsync("/api/vehicles")).StatusCode);
        var update = await Send(admin, $"/api/admin/accounts/{second.Id}", new { displayName = "Observer", enabled = true, groups = new[] { "TestObserver" } }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondSession.GetAsync("/api/vehicles")).StatusCode);
        await Login(secondSession, name);
        Assert.Equal(HttpStatusCode.Forbidden, (await secondSession.GetAsync("/api/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(secondSession, "/api/admin/accounts", new { userName = "bad", displayName = "bad", password = Password, groups = new[] { "Admin" } })).StatusCode);
        await Send(admin, $"/api/admin/accounts/{second.Id}", new { displayName = "Observer", enabled = false, groups = new[] { "TestObserver" } }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondSession.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(secondSession, "/api/auth/login", new { userName = name, password = Password })).StatusCode);

        var me = (await admin.GetFromJsonAsync<AccountView>("/api/auth/me"))!;
        var conflict = await Send(admin, $"/api/admin/accounts/{me.Id}", new { displayName = me.DisplayName, enabled = false, groups = new[] { "Admin" } }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var conflictTrace = conflict.Headers.GetValues("X-Trace-Id").Single();
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, $"/api/admin/accounts/{me.Id}", new { displayName = me.DisplayName, enabled = true, groups = Array.Empty<string>() }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(admin, "/api/admin/accounts", new { userName = "bad", displayName = "bad", password = Password, groups = new[] { "Unknown" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/dev/simulator/reset", new { })).StatusCode);

        using var oldSession = app.CreateClient();
        await Login(oldSession, "auth-test-admin");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(admin, "/api/auth/password", new { currentPassword = Password, newPassword = Password + "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldSession.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        // Restore the fixture password for repeatability; this also exercises stamp refresh.
        Assert.Equal(HttpStatusCode.NoContent, (await Send(admin, "/api/auth/password", new { currentPassword = Password + "X", newPassword = Password })).StatusCode);
        using var otherSession = app.CreateClient();
        await Login(otherSession, "auth-test-admin");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(admin, "/api/auth/logout", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await otherSession.GetAsync("/api/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/auth/me")).StatusCode);

        await using var check = app.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<IocDbContext>();
        Assert.True(await db.AuditEvents.AnyAsync(e => e.ActorId == me.Id && e.Path == "/api/admin/accounts" && e.StatusCode == 201));
        Assert.True(await db.AuditEvents.AnyAsync(e => e.ActorId == me.Id && e.Path == "/api/auth/logout" && e.StatusCode == 204));
        Assert.True(await db.AuditEvents.AnyAsync(e => e.TraceId == conflictTrace && e.StatusCode == 409));
        Assert.DoesNotContain(Password, string.Join(" ", (await db.AuditEvents.ToArrayAsync()).Select(e => e.Path + e.ResourceLocation + e.ActorName)));
    }

    [Fact]
    public void Revocation_aborts_all_connections_of_the_selected_account_only()
    {
        var connections = new AccountConnections();
        var id = Guid.NewGuid(); var aborted = 0;
        connections.Add("one", id.ToString(), () => aborted++);
        connections.Add("two", id.ToString(), () => aborted++);
        connections.Add("other", Guid.NewGuid().ToString(), () => throw new Exception("Wrong account"));
        connections.Revoke(id); connections.Revoke(id);
        Assert.Equal(2, aborted);
    }

    [PostgisFact]
    public async Task Non_admin_groups_combine_permissions_and_group_edits_revoke_stale_sessions()
    {
        await using var app = new TestApp();
        using var admin = app.CreateClient();
        await Login(admin, "auth-test-admin");
        var suffix = Guid.NewGuid().ToString("N")[..8];
        async Task<HttpClient> Create(string name, string[] groups)
        {
            Assert.Equal(HttpStatusCode.Created, (await Send(admin, "/api/admin/accounts", new { userName = name, displayName = name, password = Password, groups })).StatusCode);
            var client = app.CreateClient(); await Login(client, name); return client;
        }
        using var viewer = await Create("viewer-" + suffix, ["Viewer"]);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/gis/buildings")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.PostAsync("/hubs/telemetry/negotiate?negotiateVersion=1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/admin/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(viewer, "/api/missions", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(viewer, "/api/vehicles/Q20N-01/commands", new { type = "HOLD", idempotencyKey = suffix })).StatusCode);
        Assert.Empty((await viewer.GetFromJsonAsync<System.Text.Json.JsonElement[]>("/api/vehicles/Q20N-01/commands/available"))!);
        using var planner = await Create("planner-" + suffix, ["Planner", "IncidentOperator"]);
        var principal = (await planner.GetFromJsonAsync<AccountView>("/api/auth/me"))!;
        Assert.DoesNotContain("Admin", principal.Groups);
        Assert.Contains(Permissions.MissionsWrite, principal.Permissions);
        Assert.Contains(Permissions.AlertsWrite, principal.Permissions);
        Assert.DoesNotContain(Permissions.MissionsStart, principal.Permissions);
        var response = await Send(planner, "/api/missions", new { name = "Non-admin planned route", vehicleId = "Q20N-01", type = "Patrol", waypoints = new[] { new { latitude = 20.9915, longitude = 105.8614, altitudeMeters = 100 } } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(planner, "/api/vehicles/Q20N-01/missions/start", new { idempotencyKey = suffix })).StatusCode);
        using var flight = await Create("flight-" + suffix, ["FlightOperator"]);
        Assert.Contains(Permissions.MissionsStart, (await flight.GetFromJsonAsync<AccountView>("/api/auth/me"))!.Permissions);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(flight, "/api/missions", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(flight, "/api/vehicles/Q20N-01/commands", new { type = "HOLD", idempotencyKey = suffix })).StatusCode); // Permission passes; grounded UAV rejects HOLD.
        var custom = "Custom-" + suffix;
        Assert.Equal(HttpStatusCode.Created, (await Send(admin, "/api/admin/group-permissions", new { name = custom, permissions = new[] { Permissions.DevicesRead } })).StatusCode);
        using var limited = await Create("limited-" + suffix, [custom]);
        Assert.Equal(HttpStatusCode.OK, (await limited.GetAsync("/api/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.GetAsync("/api/missions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(admin, "/api/admin/group-permissions/" + custom, new { name = custom, permissions = new[] { Permissions.DevicesRead, Permissions.MissionsRead } }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await limited.GetAsync("/api/vehicles")).StatusCode);
        await Login(limited, "limited-" + suffix);
        Assert.Equal(HttpStatusCode.OK, (await limited.GetAsync("/api/missions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, "/api/admin/group-permissions/Admin", new { name = "Admin", permissions = new[] { Permissions.DevicesRead } }, HttpMethod.Put)).StatusCode);
        foreach (var endpoint in app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText?.StartsWith("/api") == true))
            Assert.True(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null || endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0, endpoint.RoutePattern.RawText);
    }

    [PostgisFact]
    public async Task Repeated_bad_passwords_lock_the_account_and_login_requests_are_rate_limited()
    {
        await using var app = new TestApp();
        using var admin = app.CreateClient();
        await Login(admin, "auth-test-admin");
        var name = "lockout-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(HttpStatusCode.Created, (await Send(admin, "/api/admin/accounts", new { userName = name, displayName = name, password = Password, groups = Array.Empty<string>() })).StatusCode);
        using var attempts = app.CreateClient();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(attempts, "/api/auth/login", new { userName = name, password = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(attempts, "/api/auth/login", new { userName = name, password = Password })).StatusCode);
        await using var scope = app.Services.CreateAsyncScope();
        var account = await scope.ServiceProvider.GetRequiredService<UserManager<IocAccount>>().FindByNameAsync(name);
        Assert.True(account!.LockoutEnd > DateTimeOffset.UtcNow);
        Assert.NotEqual(Password, account.PasswordHash);
        HttpStatusCode status = default;
        for (var i = 0; i < 16 && status != HttpStatusCode.TooManyRequests; i++)
            status = (await Send(attempts, "/api/auth/login", new { userName = "unknown", password = "wrong" })).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
    }

    [PostgisFact]
    public async Task Admin_membership_and_reserved_group_can_only_be_provisioned_by_the_system()
    {
        await using var app = new TestApp();
        using var admin = app.CreateClient();
        await Login(admin, "auth-test-admin");
        var me = (await admin.GetFromJsonAsync<AccountView>("/api/auth/me"))!;
        Assert.Contains("Admin", me.Groups); // The system bootstrap still works.
        Assert.DoesNotContain("Admin", (await admin.GetFromJsonAsync<string[]>("/api/admin/groups"))!);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var ordinaryName = "ordinary-" + suffix;
        var created = await Send(admin, "/api/admin/accounts", new { userName = ordinaryName, displayName = "Ordinary", password = Password, groups = new[] { " vIeWeR " } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ordinary = (await created.Content.ReadFromJsonAsync<AccountView>())!;
        Assert.Equal(new[] { "Viewer" }, ordinary.Groups);
        var variants = new[] { "Admin", "admin", "aDmIn", " Admin " };
        for (var index = 0; index < variants.Length; index++)
        {
            var reserved = variants[index];
            var name = $"forbidden-admin-{suffix}-{index}";
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, "/api/admin/accounts", new { userName = name, displayName = name, password = Password, groups = new[] { reserved } })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, $"/api/admin/accounts/{ordinary.Id}", new { displayName = "Escalated", enabled = false, groups = new[] { "Viewer", reserved } }, HttpMethod.Put)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, "/api/admin/group-permissions", new { name = reserved, permissions = Permissions.All })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, "/api/admin/group-permissions/" + Uri.EscapeDataString(reserved), new { name = reserved, permissions = Permissions.All }, HttpMethod.Put)).StatusCode);
            await using var check = app.Services.CreateAsyncScope();
            Assert.Null(await check.ServiceProvider.GetRequiredService<UserManager<IocAccount>>().FindByNameAsync(name));
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, $"/api/admin/accounts/{me.Id}", new { displayName = me.DisplayName, enabled = true, groups = new[] { "Viewer" } }, HttpMethod.Put)).StatusCode);
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IocAccount>>();
        var unchanged = (await users.FindByIdAsync(ordinary.Id.ToString()))!;
        Assert.Equal("Ordinary", unchanged.DisplayName);
        Assert.True(unchanged.Enabled);
        Assert.Equal(new[] { "Viewer" }, await users.GetRolesAsync(unchanged));
        Assert.Equal(me.Id, Assert.Single(await users.GetUsersInRoleAsync("Admin")).Id);
    }

    [PostgisFact]
    public async Task Delegated_managers_cannot_escalate_through_account_assignments_or_group_permissions()
    {
        await using var app = new TestApp();
        using var admin = app.CreateClient();
        await Login(admin, "auth-test-admin");
        var root = (await admin.GetFromJsonAsync<AccountView>("/api/auth/me"))!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var managerRole = "Manager-" + suffix;
        var lowRole = "Low-" + suffix;
        var highRole = "High-" + suffix;
        var scopePermissions = new[] { Permissions.AccountsManage, Permissions.GroupsManage, Permissions.DevicesRead };
        foreach (var group in new[] { new GroupRequest(managerRole, scopePermissions), new GroupRequest(lowRole, [Permissions.DevicesRead]), new GroupRequest(highRole, [Permissions.Land]) })
            Assert.Equal(HttpStatusCode.Created, (await Send(admin, "/api/admin/group-permissions", group)).StatusCode);
        async Task<AccountView> Create(string name, string group)
        {
            var response = await Send(admin, "/api/admin/accounts", new { userName = name, displayName = name, password = Password, groups = new[] { group } });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<AccountView>())!;
        }
        var managerName = "manager-" + suffix;
        var managerAccount = await Create(managerName, managerRole);
        var privileged = await Create("privileged-" + suffix, highRole);
        using var manager = app.CreateClient();
        await Login(manager, managerName);
        Assert.Equal(scopePermissions.Order(), (await manager.GetFromJsonAsync<string[]>("/api/admin/permissions"))!.Order());
        var assignable = (await manager.GetFromJsonAsync<string[]>("/api/admin/groups"))!;
        Assert.Contains(lowRole, assignable);
        Assert.DoesNotContain("Admin", assignable);
        Assert.DoesNotContain(highRole, assignable);
        Assert.DoesNotContain("FlightOperator", assignable);

        foreach (var forbidden in new[] { " aDmIn ", highRole, "FlightOperator" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, "/api/admin/accounts", new { userName = "denied-" + suffix, displayName = "Denied", password = Password, groups = new[] { forbidden } })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, $"/api/admin/accounts/{managerAccount.Id}", new { displayName = "Elevated", enabled = true, groups = new[] { forbidden } }, HttpMethod.Put)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, $"/api/admin/accounts/{root.Id}", new { displayName = "Tampered admin", enabled = true, groups = new[] { "Admin" } }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, $"/api/admin/accounts/{privileged.Id}", new { displayName = "Tampered privileged account", enabled = false, groups = new[] { lowRole } }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, "/api/admin/group-permissions", new GroupRequest("Escalated-" + suffix, [Permissions.Land]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, "/api/admin/group-permissions/" + managerRole, new GroupRequest(managerRole, [.. scopePermissions, Permissions.Land]), HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, "/api/admin/group-permissions/" + highRole, new GroupRequest(highRole, [Permissions.DevicesRead]), HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(manager, "/api/admin/group-permissions/admin", new GroupRequest("admin", Permissions.All), HttpMethod.Put)).StatusCode);

        // Delegation within the manager's actual permissions continues to work.
        Assert.Equal(HttpStatusCode.Created, (await Send(manager, "/api/admin/accounts", new { userName = "delegated-" + suffix, displayName = "Delegated", password = Password, groups = new[] { lowRole } })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Send(manager, "/api/admin/group-permissions", new GroupRequest("Allowed-" + suffix, [Permissions.DevicesRead]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(manager, "/api/admin/group-permissions/" + lowRole, new GroupRequest(lowRole, [Permissions.DevicesRead, Permissions.GroupsManage]), HttpMethod.Put)).StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IocAccount>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var unchanged = (await users.FindByIdAsync(managerAccount.Id.ToString()))!;
        Assert.Equal(new[] { managerRole }, await users.GetRolesAsync(unchanged));
        Assert.Equal(managerName, unchanged.DisplayName);
        Assert.Null(await users.FindByNameAsync("denied-" + suffix));
        Assert.False(await roles.RoleExistsAsync("Escalated-" + suffix));
        Assert.Equal(scopePermissions.Order(), (await roles.GetClaimsAsync((await roles.FindByNameAsync(managerRole))!)).Select(c => c.Value).Order());
        Assert.Equal(new[] { Permissions.Land }, (await roles.GetClaimsAsync((await roles.FindByNameAsync(highRole))!)).Select(c => c.Value));
        Assert.True((await users.FindByIdAsync(privileged.Id.ToString()))!.Enabled);
    }

    private static async Task Login(HttpClient client, string name)
    {
        var response = await Send(client, "/api/auth/login", new { userName = name, password = Password });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
    private static async Task<HttpResponseMessage> Send(HttpClient client, string path, object body, HttpMethod? method = null)
    {
        var csrf = (await client.GetFromJsonAsync<Csrf>("/api/auth/csrf"))!;
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.Token);
        return await client.SendAsync(request);
    }
    private sealed record Csrf(string Token);

    private sealed class TestApp : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            var connection = Environment.GetEnvironmentVariable("IOC_TEST_DATABASE")!;
            if (!(new Npgsql.NpgsqlConnectionStringBuilder(connection).Database ?? "").Contains("_e2e_", StringComparison.Ordinal))
                throw new InvalidOperationException("Use a disposable _e2e_ database.");
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services =>
            {
                // Program reads the connection before ConfigureAppConfiguration callbacks run.
                // Replace the registrations explicitly so startup also targets the disposable DB.
                services.RemoveAll<IocDbContext>();
                services.RemoveAll<IDbContextFactory<IocDbContext>>();
                services.RemoveAll<DbContextOptions<IocDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<IocDbContext>>();
                services.AddDbContextFactory<IocDbContext>(options => options.UseNpgsql(connection, p => p.UseNetTopologySuite()));
            });
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IocDatabase"] = connection,
                ["BootstrapAdmin:UserName"] = "auth-test-admin", ["BootstrapAdmin:Password"] = Password,
                ["BuildingData:SyncEnabled"] = "false",
                ["MediaStorage:WorkerEnabled"] = "false",
                ["Serilog:MinimumLevel:Default"] = "Fatal",
                ["Serilog:WriteTo:1:Args:bufferBaseFilename"] = Path.Combine(Path.GetTempPath(), "ioc-auth-test-buffer"),
                ["Serilog:WriteTo:2:Args:path"] = Path.Combine(Path.GetTempPath(), "ioc-auth-tests-.clef")
            }));
        }
    }
}
