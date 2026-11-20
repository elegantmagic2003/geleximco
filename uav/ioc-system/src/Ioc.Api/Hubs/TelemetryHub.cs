using Microsoft.AspNetCore.SignalR;
using Ioc.Api.Security;
using Ioc.Api.Persistence;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ioc.Api.Hubs;

public sealed class TelemetryHub(AccountConnections connections, IDbContextFactory<IocDbContext> contexts, IOptions<IdentityOptions> identity) : Hub
{
    public override async Task OnConnectedAsync()
    {
        connections.Add(Context.ConnectionId, Context.UserIdentifier!, Context.Abort);
        await using var db = await contexts.CreateDbContextAsync(Context.ConnectionAborted);
        var id = Guid.TryParse(Context.UserIdentifier, out var accountId) ? accountId : Guid.Empty;
        var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, Context.ConnectionAborted);
        if (account is not { Enabled: true } || account.SecurityStamp != Context.User?.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType))
        { connections.Remove(Context.ConnectionId); Context.Abort(); return; }
        foreach (var permission in new[] { Permissions.DevicesRead, Permissions.CommandsRead })
            if (Context.User!.Has(permission)) await Groups.AddToGroupAsync(Context.ConnectionId, permission, Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

