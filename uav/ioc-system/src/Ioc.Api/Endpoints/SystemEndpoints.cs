using Ioc.Api.Services;
using Ioc.Api.Security;

namespace Ioc.Api.Endpoints;

public static class SystemEndpoints
{
    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/health", () => Results.Ok(new
        {
            status = "ok",
            adapter = "simulator",
            timestamp = DateTimeOffset.UtcNow
        })).AllowAnonymous();

        var environment = endpoints.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
        if (environment.IsDevelopment())
        {
            endpoints.MapPost("/api/dev/simulator/reset", async (
                SimulatedUaGateway simulator,
                CancellationToken cancellationToken) =>
            {
                await simulator.ResetAsync(cancellationToken);
                return Results.Ok(new { status = "reset", timestamp = DateTimeOffset.UtcNow });
            }).RequireAuthorization(Permissions.SystemManage);
        }

        return endpoints;
    }
}
