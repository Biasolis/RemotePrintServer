using RemotePrintServer.Models;
using RemotePrintServer.Services;

namespace RemotePrintServer.Middleware;

public sealed class TokenAuthMiddleware(RequestDelegate next, AccessTokenProvider tokens)
{
    public const string HeaderName = "X-Access-Token";

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api") && !path.StartsWithSegments("/api/health")
            && !tokens.IsValid(context.Request.Headers[HeaderName]))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new PrintResult(false, "Senha de acesso ausente ou incorreta."));
            return;
        }
        await next(context);
    }
}
