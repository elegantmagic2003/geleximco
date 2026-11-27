using System.Text.Json;
using Ioc.Api.Security;
using Ioc.Api.Services;

namespace Ioc.Api.Endpoints;

public static class SurveillanceEndpoints
{
    public static IEndpointRouteBuilder MapSurveillanceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/surveillance/sources", async (SurveillanceService surveillance, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try { return Results.Ok(await surveillance.GetSourcesAsync(ct)); }
            catch (Exception error) when (error is HttpRequestException or JsonException || error is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                    detail: "Không lấy được danh sách nguồn video. Kiểm tra kết nối máy chủ video rồi thử lại.");
            }
        }).RequireAuthorization(Permissions.CameraRead);
        return app;
    }
}
