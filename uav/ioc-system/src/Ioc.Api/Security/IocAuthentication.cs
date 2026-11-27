using System.Diagnostics;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Ioc.Api.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Serilog.Context;

namespace Ioc.Api.Security;

public static class IocAuthentication
{
    public const string Admin = "Admin";

    public static IServiceCollection AddIocAuthentication(this IServiceCollection services, bool development)
    {
        services.AddIdentityCore<IocAccount>(options =>
        {
            options.Password.RequiredLength = 12;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<IocDbContext>().AddSignInManager();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "ioc.session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
            options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
        services.AddAuthorization(Permissions.Configure);
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "ioc.csrf";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1) }));
        });
        services.AddSingleton<AccountConnections>();
        return services;
    }

    public static async Task InitializeAdminAsync(IServiceProvider services, IConfiguration configuration)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IocDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(479201135)");
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IocAccount>>();
        foreach (var (name, permissions) in Permissions.Defaults)
        {
            var group = await roles.FindByNameAsync(name);
            var created = group is null;
            if (created) { group = new(name) { Id = Guid.NewGuid() }; Ensure(await roles.CreateAsync(group)); }
            if (created || name == Admin)
            {
                var existing = (await roles.GetClaimsAsync(group!)).Where(c => c.Type == Permissions.Claim).Select(c => c.Value).ToHashSet();
                foreach (var permission in permissions.Except(existing)) Ensure(await roles.AddClaimAsync(group!, new(Permissions.Claim, permission)));
            }
        }
        if (!(await users.GetUsersInRoleAsync(Admin)).Any(u => u.Enabled))
        {
            var name = configuration["BootstrapAdmin:UserName"] ?? "admin";
            var password = configuration["BootstrapAdmin:Password"];
            if (string.IsNullOrWhiteSpace(password) || password.Length > 128)
                throw new InvalidOperationException("Configure BootstrapAdmin:Password in user secrets/environment to create the first administrator (12-128 characters).");
            if (await users.FindByNameAsync(name) is not null)
                throw new InvalidOperationException("Bootstrap administrator name already exists. Restore its Admin membership explicitly; existing accounts are never silently elevated.");
            var account = new IocAccount { Id = Guid.NewGuid(), UserName = name, DisplayName = "Quản trị hệ thống" };
            Ensure(await users.CreateAsync(account, password));
            Ensure(await users.AddToRoleAsync(account, Admin));
        }
        await transaction.CommitAsync();
    }

    public static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded) throw new ArgumentException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    public static IApplicationBuilder UseIocAudit(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        using var userLog = LogContext.PushProperty("UserId", context.User.FindFirstValue(ClaimTypes.NameIdentifier));
        var mediaRead = context.Request.Path.StartsWithSegments("/api/media") && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method));
        if (!context.Request.Path.StartsWithSegments("/api") || (!mediaRead && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))) || HttpMethods.IsOptions(context.Request.Method))
        { await next(); return; }
        await using var db = await context.RequestServices.GetRequiredService<IDbContextFactory<IocDbContext>>().CreateDbContextAsync();
        var entry = new AuditEvent
        {
            Method = context.Request.Method, Path = context.Request.Path.ToString()[..Math.Min(context.Request.Path.ToString().Length, 1000)],
            TraceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier,
            Timestamp = DateTimeOffset.UtcNow
        };
        db.AuditEvents.Add(entry);
        await db.SaveChangesAsync(); // Persist the attempt before executing a mutation.
        var completed = false;
        try { await next(); completed = true; }
        finally
        {
            entry.ActorId = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
            entry.ActorName = context.User.Identity?.Name;
            entry.StatusCode = completed ? context.Response.StatusCode : 500;
            entry.ResourceLocation = context.Response.Headers.Location.ToString();
            try { await db.SaveChangesAsync(); }
            catch (Exception e) { context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Audit").LogCritical(e, "Audit event {AuditId} could not be finalized; its persisted attempt remains pending", entry.Id); }
        }
    });

    public static IApplicationBuilder UseIocCsrf(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method))
        {
            try { await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException)
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { detail = "Phiên xác thực yêu cầu đã thay đổi. Tải lại trang và thử lại.", code = "invalid_csrf" });
                return;
            }
        }
        await next();
    });
}
