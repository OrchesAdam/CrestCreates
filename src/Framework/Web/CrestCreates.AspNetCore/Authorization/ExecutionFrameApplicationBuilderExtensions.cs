using System;
using Microsoft.AspNetCore.Builder;

namespace CrestCreates.AspNetCore.Authorization;

public static class ExecutionFrameApplicationBuilderExtensions
{
    /// <summary>
    /// Installs the single admission middleware. Must run after authentication and before any
    /// component that consumes the frame (authorization, capability pipeline, handlers).
    /// </summary>
    public static IApplicationBuilder UseExecutionFrame(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.UseMiddleware<ExecutionFrameMiddleware>();
    }
}
