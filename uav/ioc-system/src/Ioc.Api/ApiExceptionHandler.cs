using Ioc.Api.Domain;
using Ioc.Api.Services;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;

namespace Ioc.Api;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (status, title, detail) = exception switch
        {
            PreflightRejectedException => (StatusCodes.Status409Conflict, "Preflight rejected", exception.Message),
            KeyNotFoundException => (StatusCodes.Status404NotFound, "Resource not found", exception.Message),
            MissionValidationException => (StatusCodes.Status400BadRequest, "Mission validation failed", exception.Message),
            TrafficAlertValidationException => (StatusCodes.Status400BadRequest, "Traffic alert validation failed", exception.Message),
            ArgumentException => (StatusCodes.Status400BadRequest, "Invalid request", exception.Message),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Concurrent update conflict", "The resource changed while the request was being processed."),
            DbUpdateException => (StatusCodes.Status409Conflict, "Database constraint conflict", "The request conflicts with the current persisted state."),
            InvalidOperationException => (StatusCodes.Status409Conflict, "Operation conflict", exception.Message),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected server error", "The server could not complete the request.")
        };

        if (status >= 500)
            logger.LogError(exception, "Unhandled API error for {Method} {Path}.", httpContext.Request.Method, httpContext.Request.Path);
        else
            logger.LogWarning("API request rejected with status {StatusCode}: {Reason}.", status, detail);

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path
        };
        problem.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        if (exception is PreflightRejectedException preflight)
            problem.Extensions["assessment"] = preflight.Assessment;
        if (exception is MissionValidationException missionValidation)
            problem.Extensions["errors"] = missionValidation.Errors;
        if (exception is TrafficAlertValidationException alertValidation)
            problem.Extensions["errors"] = alertValidation.Errors;

        httpContext.Response.StatusCode = status;
        httpContext.Response.ContentType = "application/problem+json";
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
