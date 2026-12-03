using CrestCreates.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace CrestCreates.Web;

/// <summary>
/// Withholds request admission while the optional SQL log sink is still activating. The sink
/// activates in the host's StartedAsync phase, after the web server has begun listening; without
/// this gate a request admitted in that window could execute before activation is proven.
/// </summary>
public static class CrestLoggingReadinessMiddlewareExtensions
{
    public static IApplicationBuilder UseCrestLoggingReadiness(this IApplicationBuilder app)
    {
        if (app.ApplicationServices.GetService(typeof(ICrestLoggingReadiness)) is not ICrestLoggingReadiness readiness)
        {
            return app;
        }

        return app.Use(async (context, next) =>
        {
            if (!readiness.IsLoggingReady && !context.Request.Path.StartsWithSegments("/health"))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "1";
                return;
            }

            await next();
        });
    }
}
