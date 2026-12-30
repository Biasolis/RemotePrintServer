using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public interface IOfficeConverter
{
    bool IsAvailable { get; }
    /// <summary>Converte .doc/.docx em PDF dentro de <paramref name="outputFolder"/> e devolve o caminho do PDF.</summary>
    Task<string> ToPdfAsync(string inputPath, string outputFolder, CancellationToken ct);
}

/// <summary>Conversão com o LibreOffice, que, ao contrário do Word, pode rodar dentro de um serviço.</summary>
public sealed class LibreOfficeConverter(
    IOptions<PrintingOptions> options,
    IWebHostEnvironment environment,
    ILogger<LibreOfficeConverter> logger) : IOfficeConverter
{
    // O LibreOffice não aceita duas conversões no mesmo perfil.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsAvailable => FindExecutable() is not null;

    private string? FindExecutable()
    {
        string[] candidates =
        [
            Environment.ExpandEnvironmentVariables(options.Value.LibreOfficePath),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.com"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.com")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Um .docx é um ZIP; confirma que é mesmo um documento do Word.</summary>
    public static bool IsWordPackage(Stream content)
    {
        try
        {
            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            return zip.GetEntry("word/document.xml") is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public async Task<string> ToPdfAsync(string inputPath, string outputFolder, CancellationToken ct)
    {
        var executable = FindExecutable()
            ?? throw new PrintException("Para Word (.doc/.docx), instale o LibreOffice no computador servidor.");

        await _gate.WaitAsync(ct);
        var profile = Path.GetFullPath("App_Data/libreoffice-profile", environment.ContentRootPath);
        var success = false;
        try
        {
            PrepareProfile(profile);
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[]
                     {
                         "--headless", "--norestore", "--nologo", "--nodefault", "--nolockcheck", "--nofirststartwizard",
                         $"-env:UserInstallation={new Uri(profile).AbsoluteUri}",
                         "--convert-to", "pdf", "--outdir", outputFolder, inputPath
                     })
                info.ArgumentList.Add(argument);

            using var process = Process.Start(info)
                ?? throw new PrintException("Não foi possível iniciar o LibreOffice.");
            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(10));
                throw;
            }

            var pdf = Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(inputPath) + ".pdf");
            if (process.ExitCode != 0 || !File.Exists(pdf))
                throw new PrintException("Não foi possível converter o documento do Word. Ele pode estar corrompido ou protegido por senha.");

            success = true;
            return pdf;
        }
        catch (Win32Exception ex)
        {
            throw new PrintException("Não foi possível executar o LibreOffice.", ex);
        }
        finally
        {
            // Depois de uma falha o perfil pode ficar travado; é recriado na próxima vez.
            if (!success) TryDelete(profile);
            _gate.Release();
        }
    }

    /// <summary>Desliga macros e o carregamento de conteúdo externo citado nos documentos.</summary>
    private static void PrepareProfile(string profile)
    {
        var user = Path.Combine(profile, "user");
        var file = Path.Combine(user, "registrymodifications.xcu");
        if (File.Exists(file)) return;

        Directory.CreateDirectory(user);
        static string Item(string name, string value) =>
            $"<item oor:path=\"/org.openoffice.Office.Common/Security/Scripting\"><prop oor:name=\"{name}\" oor:op=\"fuse\"><value>{value}</value></prop></item>";
        File.WriteAllText(file,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<oor:items xmlns:oor=\"http://openoffice.org/2001/registry\" xmlns:xs=\"http://www.w3.org/2001/XMLSchema\">" +
            Item("DisableMacrosExecution", "true") +
            Item("MacroSecurityLevel", "3") +
            Item("BlockUntrustedRefererLinks", "true") +
            "</oor:items>");
    }

    private void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Não foi possível limpar o perfil do LibreOffice: {Error}", ex.GetType().Name);
        }
    }
}

public sealed class OfficePrintService(IOfficeConverter converter, PdfPrintService pdf, TempFileStore store) : IDocumentPrinter
{
    public bool CanPrint(DocumentKind kind) => kind is DocumentKind.Doc or DocumentKind.Docx;

    public async Task PrintAsync(PrintRequest request, CancellationToken ct)
    {
        var folder = store.CreateWorkFolder();
        try
        {
            var converted = await converter.ToPdfAsync(request.FilePath, folder, ct);
            await pdf.PrintAsync(request with { FilePath = converted, Kind = DocumentKind.Pdf }, ct);
        }
        finally
        {
            store.DeleteWorkFolder(folder);
        }
    }
}
