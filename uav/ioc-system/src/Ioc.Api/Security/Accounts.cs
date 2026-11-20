using Microsoft.AspNetCore.Identity;

namespace Ioc.Api.Security;

public sealed class IocAccount : IdentityUser<Guid>
{
    public required string DisplayName { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed class AuditEvent
{
    public long Id { get; set; }
    public Guid? ActorId { get; set; }
    public string? ActorName { get; set; }
    public required string Method { get; set; }
    public required string Path { get; set; }
    public required string TraceId { get; set; }
    public string? ResourceLocation { get; set; }
    public int StatusCode { get; set; }
    public DateTimeOffset Timestamp { get; set; }
}

public sealed record AccountView(Guid Id, string UserName, string DisplayName, bool Enabled, IReadOnlyList<string> Groups)
{
    public string[] Permissions { get; init; } = [];
}
public sealed record GroupRequest(string Name, string[] Permissions);
public sealed record LoginRequest(string UserName, string Password);
public sealed record CreateAccountRequest(string UserName, string DisplayName, string Password, string[] Groups);
public sealed record UpdateAccountRequest(string DisplayName, bool Enabled, string[] Groups);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
