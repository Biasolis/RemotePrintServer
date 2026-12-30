using RemotePrintServer.Models;

namespace RemotePrintServer.Middleware;

public sealed class ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // O cliente desistiu da requisição.
        }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            var (status, message) = ex switch
            {
                BadHttpRequestException bad when bad.StatusCode == 413 => (413, "Arquivo maior que o limite permitido."),
                BadHttpRequestException bad => (bad.StatusCode, "Requisição inválida."),
                InvalidDataException => (413, "Arquivo maior que o limite ou formulário inválido."),
                _ => (500, "Erro interno no servidor.")
            };
            if (status == 500) logger.LogError(ex, "Erro não tratado");

            context.Response.Clear();
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new PrintResult(false, message));
        }
    }
}
