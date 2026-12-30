using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public interface IDocumentPrinter
{
    bool CanPrint(DocumentKind kind);
    /// <summary>Retorna quando o documento foi entregue ao spooler.</summary>
    Task PrintAsync(PrintRequest request, CancellationToken ct);
}

public sealed class PdfPrintService(IOptions<PrintingOptions> options, ILogger<PdfPrintService> logger) : IDocumentPrinter
{
    public bool CanPrint(DocumentKind kind) => kind == DocumentKind.Pdf;

    public string? FindExecutable()
    {
        string[] candidates =
        [
            // Cópia que o instalador coloca junto do aplicativo.
            Path.Combine(AppContext.BaseDirectory, "SumatraPDF", "SumatraPDF.exe"),
            Environment.ExpandEnvironmentVariables(options.Value.SumatraPdfPath),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SumatraPDF", "SumatraPDF.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SumatraPDF", "SumatraPDF.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    public static ProcessStartInfo BuildStartInfo(string executable, PrintRequest request)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // ArgumentList faz o escape; nomes com espaços ou aspas não viram comandos.
        info.ArgumentList.Add("-print-to");
        info.ArgumentList.Add(request.PrinterName);
        info.ArgumentList.Add("-print-settings");
        info.ArgumentList.Add($"{request.Copies}x,fit");
        info.ArgumentList.Add("-silent");
        info.ArgumentList.Add(request.FilePath);
        return info;
    }

    public async Task PrintAsync(PrintRequest request, CancellationToken ct)
    {
        var executable = FindExecutable()
            ?? throw new PrintException("SumatraPDF não encontrado no servidor. Verifique Printing:SumatraPdfPath.");

        Process process;
        try
        {
            process = Process.Start(BuildStartInfo(executable, request))
                ?? throw new PrintException("Não foi possível iniciar o SumatraPDF.");
        }
        catch (Win32Exception ex)
        {
            throw new PrintException("Não foi possível iniciar o SumatraPDF.", ex);
        }

        using (process)
        {
            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("SumatraPDF excedeu o tempo limite ou o servidor está encerrando");
                await KillAsync(process);
                throw;
            }

            if (process.ExitCode != 0)
                throw new PrintException($"O SumatraPDF não conseguiu imprimir o PDF (código {process.ExitCode}).");
        }
    }

    private async Task KillAsync(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(limit.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or OperationCanceledException)
        {
            logger.LogWarning("Falha ao encerrar o SumatraPDF: {Error}", ex.GetType().Name);
        }
    }
}
