using System.Security.Claims;
using Ioc.Api.Persistence;
using Ioc.Api.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Ioc.Api.Endpoints;

public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/auth");
        auth.MapGet("/csrf", (HttpContext context, IAntiforgery csrf) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { token = csrf.GetAndStoreTokens(context).RequestToken });
        }).AllowAnonymous();
        auth.MapPost("/login", async (LoginRequest request, UserManager<IocAccount> users, SignInManager<IocAccount> signIn, HttpContext context) =>
        {
            if (string.IsNullOrWhiteSpace(request.UserName) || request.UserName.Length > 256 || string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
                return Results.Json(new { detail = "Tên đăng nhập hoặc mật khẩu không đúng, hoặc tài khoản đang bị khóa." }, statusCode: 401);
            var account = await users.FindByNameAsync(request.UserName);
            var result = account is { Enabled: true }
                ? await signIn.CheckPasswordSignInAsync(account, request.Password, lockoutOnFailure: true) : SignInResult.Failed;
            if (!result.Succeeded) return Results.Json(new { detail = "Tên đăng nhập hoặc mật khẩu không đúng, hoặc tài khoản đang bị khóa." }, statusCode: 401);
            await signIn.SignInAsync(account!, isPersistent: false);
            context.User = await signIn.CreateUserPrincipalAsync(account!);
            return Results.Ok(await View(account!, users, context.User));
        }).AllowAnonymous().RequireRateLimiting("login");
        var signedIn = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        auth.MapGet("/me", async (ClaimsPrincipal principal, UserManager<IocAccount> users, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await View((await users.GetUserAsync(principal))!, users, principal));
        }).RequireAuthorization(signedIn);
        auth.MapPost("/logout", async (ClaimsPrincipal principal, UserManager<IocAccount> users, SignInManager<IocAccount> signIn, AccountConnections connections) =>
        {
            var account = (await users.GetUserAsync(principal))!;
            IocAuthentication.Ensure(await users.UpdateSecurityStampAsync(account));
            connections.Revoke(account.Id);
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization(signedIn);
        auth.MapPost("/password", async (ChangePasswordRequest request, ClaimsPrincipal principal, UserManager<IocAccount> users, SignInManager<IocAccount> signIn, AccountConnections connections) =>
        {
            if (string.IsNullOrEmpty(request.CurrentPassword) || request.CurrentPassword.Length > 128 || string.IsNullOrEmpty(request.NewPassword) || request.NewPassword.Length > 128)
                throw new ArgumentException("Mật khẩu phải có 12–128 ký tự.");
            var account = (await users.GetUserAsync(principal))!;
            IocAuthentication.Ensure(await users.ChangePasswordAsync(account, request.CurrentPassword, request.NewPassword));
            connections.Revoke(account.Id);
            await signIn.RefreshSignInAsync(account);
            return Results.NoContent();
        }).RequireAuthorization(signedIn);

        var admin = endpoints.MapGroup("/api/admin");
        admin.MapGet("/groups", async (RoleManager<IdentityRole<Guid>> roles) => Results.Ok(await roles.Roles.OrderBy(r => r.Name).Select(r => r.Name).ToArrayAsync())).RequireAuthorization(Permissions.AccountsManage);
        admin.MapGet("/accounts", async (UserManager<IocAccount> users) =>
        {
            var result = new List<AccountView>();
            foreach (var account in await users.Users.OrderBy(u => u.UserName).ToArrayAsync()) result.Add(await View(account, users));
            return Results.Ok(result);
        }).RequireAuthorization(Permissions.AccountsManage);
        admin.MapPost("/accounts", async (CreateAccountRequest request, UserManager<IocAccount> users, RoleManager<IdentityRole<Guid>> roles, IocDbContext db) =>
        {
            await Validate(request.DisplayName, request.Groups, roles);
            if (string.IsNullOrWhiteSpace(request.UserName) || request.UserName.Length > 64 || string.IsNullOrEmpty(request.Password) || request.Password.Length > 128)
                throw new ArgumentException("Tên đăng nhập tối đa 64 ký tự; mật khẩu phải có 12–128 ký tự.");
            await using var transaction = await db.Database.BeginTransactionAsync();
            var account = new IocAccount { Id = Guid.NewGuid(), UserName = request.UserName.Trim(), DisplayName = request.DisplayName.Trim() };
            IocAuthentication.Ensure(await users.CreateAsync(account, request.Password));
            IocAuthentication.Ensure(await users.AddToRolesAsync(account, request.Groups));
            await transaction.CommitAsync();
            return Results.Created($"/api/admin/accounts/{account.Id}", await View(account, users));
        }).RequireAuthorization(Permissions.AccountsManage);
        admin.MapPut("/accounts/{id:guid}", async (Guid id, UpdateAccountRequest request, UserManager<IocAccount> users, RoleManager<IdentityRole<Guid>> roles, IocDbContext db, AccountConnections connections) =>
        {
            await Validate(request.DisplayName, request.Groups, roles);
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(479201135)");
            var account = await users.FindByIdAsync(id.ToString()) ?? throw new KeyNotFoundException("Không tìm thấy tài khoản.");
            var previous = await users.GetRolesAsync(account);
            if (account.Enabled && previous.Contains(IocAuthentication.Admin) && (!request.Enabled || !request.Groups.Contains(IocAuthentication.Admin)) &&
                (await users.GetUsersInRoleAsync(IocAuthentication.Admin)).Count(a => a.Enabled && a.Id != id) == 0)
                throw new InvalidOperationException("Phải giữ ít nhất một tài khoản Admin đang hoạt động.");
            account.DisplayName = request.DisplayName.Trim(); account.Enabled = request.Enabled;
            IocAuthentication.Ensure(await users.UpdateAsync(account));
            IocAuthentication.Ensure(await users.RemoveFromRolesAsync(account, previous.Except(request.Groups)));
            IocAuthentication.Ensure(await users.AddToRolesAsync(account, request.Groups.Except(previous)));
            IocAuthentication.Ensure(await users.UpdateSecurityStampAsync(account));
            await transaction.CommitAsync();
            connections.Revoke(id);
            return Results.Ok(await View(account, users));
        }).RequireAuthorization(Permissions.AccountsManage);
        admin.MapGet("/audit", async (IocDbContext db) => Results.Ok(await db.AuditEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(100).ToArrayAsync())).RequireAuthorization(Permissions.AuditRead);
        admin.MapGet("/permissions", () => Results.Ok(Permissions.All)).RequireAuthorization(Permissions.GroupsManage);
        admin.MapGet("/group-permissions", async (RoleManager<IdentityRole<Guid>> roles) =>
        {
            var result = new List<GroupRequest>();
            foreach (var role in await roles.Roles.OrderBy(r => r.Name).ToArrayAsync())
                result.Add(new(role.Name!, (await roles.GetClaimsAsync(role)).Where(c => c.Type == Permissions.Claim).Select(c => c.Value).Order().ToArray()));
            return Results.Ok(result);
        }).RequireAuthorization(Permissions.GroupsManage);
        admin.MapPost("/group-permissions", async (GroupRequest request, RoleManager<IdentityRole<Guid>> roles, IocDbContext db) =>
        {
            ValidatePermissions(request);
            await using var transaction = await db.Database.BeginTransactionAsync();
            var group = new IdentityRole<Guid>(request.Name.Trim()) { Id = Guid.NewGuid() };
            IocAuthentication.Ensure(await roles.CreateAsync(group));
            foreach (var permission in request.Permissions) IocAuthentication.Ensure(await roles.AddClaimAsync(group, new(Permissions.Claim, permission)));
            await transaction.CommitAsync();
            return Results.Created($"/api/admin/group-permissions/{Uri.EscapeDataString(group.Name!)}", request);
        }).RequireAuthorization(Permissions.GroupsManage);
        admin.MapPut("/group-permissions/{name}", async (string name, GroupRequest request, RoleManager<IdentityRole<Guid>> roles, UserManager<IocAccount> users, IocDbContext db, AccountConnections connections) =>
        {
            ValidatePermissions(request);
            if (!string.Equals(name, request.Name, StringComparison.Ordinal)) throw new ArgumentException("Không đổi tên nhóm khi cập nhật quyền.");
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(479201135)");
            var group = await roles.FindByNameAsync(name) ?? throw new KeyNotFoundException("Không tìm thấy nhóm quyền.");
            if (group.Name == IocAuthentication.Admin && !request.Permissions.Order().SequenceEqual(Permissions.All.Order()))
                throw new InvalidOperationException("Nhóm Admin phải giữ toàn bộ quyền.");
            foreach (var claim in (await roles.GetClaimsAsync(group)).Where(c => c.Type == Permissions.Claim)) IocAuthentication.Ensure(await roles.RemoveClaimAsync(group, claim));
            foreach (var permission in request.Permissions) IocAuthentication.Ensure(await roles.AddClaimAsync(group, new(Permissions.Claim, permission)));
            var members = await users.GetUsersInRoleAsync(group.Name!);
            foreach (var user in members) IocAuthentication.Ensure(await users.UpdateSecurityStampAsync(user));
            await transaction.CommitAsync();
            foreach (var user in members) connections.Revoke(user.Id);
            return Results.Ok(request);
        }).RequireAuthorization(Permissions.GroupsManage);
        return endpoints;
    }

    private static async Task<AccountView> View(IocAccount account, UserManager<IocAccount> users, ClaimsPrincipal? principal = null) =>
        new(account.Id, account.UserName!, account.DisplayName, account.Enabled, (await users.GetRolesAsync(account)).Order().ToArray()) { Permissions = principal?.GetPermissions() ?? [] };

    private static void ValidatePermissions(GroupRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 64 || request.Permissions is null || request.Permissions.Length > Permissions.All.Length ||
            request.Permissions.Distinct().Count() != request.Permissions.Length || request.Permissions.Except(Permissions.All).Any())
            throw new ArgumentException("Tên nhóm hoặc danh sách quyền không hợp lệ.");
    }

    private static async Task Validate(string name, string[] groups, RoleManager<IdentityRole<Guid>> roles)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || groups is null || groups.Length > 32 || groups.Distinct(StringComparer.OrdinalIgnoreCase).Count() != groups.Length)
            throw new ArgumentException("Tên hiển thị tối đa 120 ký tự; danh sách nhóm quyền phải hợp lệ và không trùng lặp.");
        foreach (var group in groups)
            if (string.IsNullOrWhiteSpace(group) || !await roles.RoleExistsAsync(group)) throw new ArgumentException("Nhóm quyền không tồn tại.");
    }
}
