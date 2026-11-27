using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace Ioc.Api.Security;

public static class Permissions
{
    public const string Claim = "permission";
    public const string DevicesRead = "devices.read";
    public const string CameraRead = "camera.read";
    public const string CommandsRead = "commands.read";
    public const string MissionsRead = "missions.read";
    public const string MissionsWrite = "missions.write";
    public const string MissionsDelete = "missions.delete";
    public const string MissionsAssign = "missions.assign";
    public const string MissionsPreflight = "missions.preflight";
    public const string MissionsStart = "missions.start";
    public const string ExecutionsRead = "executions.read";
    public const string ExecutionsAmend = "executions.amend";
    public const string Hold = "commands.hold";
    public const string Resume = "commands.resume";
    public const string Rth = "commands.rth";
    public const string Land = "commands.land";
    public const string ManualFlight = "commands.manual";
    public const string AlertsRead = "alerts.read";
    public const string AlertsWrite = "alerts.write";
    public const string AlertsResolve = "alerts.resolve";
    public const string MapRead = "map.read";
    public const string AccountsManage = "accounts.manage";
    public const string GroupsManage = "groups.manage";
    public const string AuditRead = "audit.read";
    public const string SystemManage = "system.manage";
    public const string MediaRead = "media.read";
    public const string MediaWrite = "media.write";
    public const string MediaManage = "media.manage";

    public static readonly string[] All = [DevicesRead, CameraRead, CommandsRead, MissionsRead, MissionsWrite, MissionsDelete,
        MissionsAssign, MissionsPreflight, MissionsStart, ExecutionsRead, ExecutionsAmend, Hold, Resume, Rth, Land, ManualFlight,
        AlertsRead, AlertsWrite, AlertsResolve, MapRead, AccountsManage, GroupsManage, AuditRead, SystemManage, MediaRead, MediaWrite, MediaManage];
    private static readonly string[] Read = [DevicesRead, CameraRead, CommandsRead, MissionsRead, ExecutionsRead, AlertsRead, MapRead, MediaRead];
    public static readonly IReadOnlyDictionary<string, string[]> Defaults = new Dictionary<string, string[]>
    {
        ["Admin"] = All,
        ["Viewer"] = Read,
        ["IncidentOperator"] = [.. Read, AlertsWrite, AlertsResolve, MediaWrite],
        ["Planner"] = [.. Read, MissionsWrite, MissionsDelete, MissionsAssign, MissionsPreflight],
        ["FlightOperator"] = [.. Read, MissionsPreflight, MissionsStart, ExecutionsAmend, Hold, Resume, Rth, Land, MediaWrite]
    };
    public static bool Has(this ClaimsPrincipal user, string permission) => user.HasClaim(Claim, permission);
    public static string[] GetPermissions(this ClaimsPrincipal user) => user.FindAll(Claim).Select(c => c.Value).Distinct().Order().ToArray();
    public static string Command(string type) => type.Trim().ToUpperInvariant() switch
    {
        "HOLD" => Hold, "RESUME" => Resume, "RTH" => Rth, "LAND" => Land, _ => ManualFlight
    };
    public static void Configure(AuthorizationOptions options)
    {
        // New endpoints remain closed until their required permission is explicitly mapped.
        options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireAssertion(_ => false).Build();
        foreach (var permission in All)
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(Claim, permission));
    }
}
