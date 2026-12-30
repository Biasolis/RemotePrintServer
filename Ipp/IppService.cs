using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;
using RemotePrintServer.Services;

namespace RemotePrintServer.Ipp;

/// <summary>Impressora IPP virtual: cada impressora do servidor vira um endereço que Windows e macOS adicionam.</summary>
public sealed class IppService(
    PrintJobService queue,
    TempFileStore store,
    IOptions<PrintingOptions> printing,
    ILogger<IppService> logger)
{
    private const short Ok = 0x0000, BadRequest = 0x0400, NotPossible = 0x0404, NotFound = 0x0406,
        FormatNotSupported = 0x040A, OperationNotSupported = 0x0501, Busy = 0x0507;

    private sealed class Entry
    {
        public required int Id { get; init; }
        public required string Printer { get; init; }
        public required string Name { get; init; }
        public required int Copies { get; init; }
        public PrintJob? Job { get; set; }
        public bool Canceled { get; set; }
        public DateTime Created { get; } = DateTime.UtcNow;
    }

    private readonly ConcurrentDictionary<int, Entry> _jobs = new();
    private readonly DateTime _started = DateTime.UtcNow;
    private int _lastId;

    public async Task<IppMessage> HandleAsync(IppMessage request, Stream document, string printer, string printerUri, CancellationToken ct)
    {
        foreach (var old in _jobs.Values.Where(e => e.Created < DateTime.UtcNow.AddHours(-1)))
            _jobs.TryRemove(old.Id, out _);

        logger.LogDebug("Pedido IPP: operação 0x{Operation:X4}, versão {Major}.{Minor}", request.Code, request.Major, request.Minor);
        switch (request.Code)
        {
            case 0x000B: // Get-Printer-Attributes
                return Describe(request, printer, printerUri);

            case 0x0004: // Validate-Job
                return Reply(request, Ok);

            case 0x0002: // Print-Job
            case 0x0005: // Create-Job
            {
                var entry = new Entry
                {
                    Id = Interlocked.Increment(ref _lastId),
                    Printer = printer,
                    Name = Clean(request.GetString("job-name")),
                    Copies = Math.Clamp(request.GetInt("copies") ?? 1, 1, Math.Max(1, printing.Value.MaxCopies))
                };
                _jobs[entry.Id] = entry;
                return request.Code == 0x0002
                    ? await SubmitAsync(request, entry, document, printerUri, ct)
                    : JobReply(request, entry, printerUri);
            }

            case 0x0006: // Send-Document
            {
                if (FindJob(request) is not { } entry || entry.Printer != printer) return Reply(request, NotFound);
                // Um documento por trabalho; o "last-document" vazio só encerra.
                if (entry.Job is not null) return JobReply(request, entry, printerUri);
                return await SubmitAsync(request, entry, document, printerUri, ct);
            }

            case 0x003B: // Close-Job
            case 0x0009: // Get-Job-Attributes
                return FindJob(request) is { } found ? JobReply(request, found, printerUri) : Reply(request, NotFound);

            case 0x0008: // Cancel-Job: só antes de o documento entrar na fila
                if (FindJob(request) is not { } target) return Reply(request, NotFound);
                if (target.Job is not null) return Reply(request, NotPossible);
                target.Canceled = true;
                return Reply(request, Ok);

            case 0x000A: // Get-Jobs
            {
                var completed = request.GetString("which-jobs") == "completed";
                var response = Reply(request, Ok);
                foreach (var entry in _jobs.Values.Where(e => e.Printer == printer && State(e) >= 7 == completed).OrderBy(e => e.Id))
                    AddJob(response, entry, printerUri);
                return response;
            }

            case 0x003C: // Identify-Printer
                return Reply(request, Ok);

            default:
                return Reply(request, OperationNotSupported);
        }
    }

    private async Task<IppMessage> SubmitAsync(IppMessage request, Entry entry, Stream document, string uri, CancellationToken ct)
    {
        var folder = store.CreateWorkFolder();
        try
        {
            var received = Path.Combine(folder, "documento");
            await using (var file = File.Create(received))
                await document.CopyToAsync(file, ct);

            await using var input = File.OpenRead(received);
            // O Create-Job sem documento ainda espera o Send-Document.
            if (input.Length == 0)
            {
                if (request.Code == 0x0006) return JobReply(request, entry, uri);
                _jobs.TryRemove(entry.Id, out _);
                return Reply(request, BadRequest);
            }

            var header = new byte[FileValidator.HeaderLength];
            var read = await input.ReadAtLeastAsync(header, header.Length, false, ct);
            input.Position = 0;

            string path;
            DocumentKind kind;
            if (header.AsSpan(0, read).StartsWith("RaS2"u8) || header.AsSpan(0, read).StartsWith("UNIRAST"u8))
            {
                var converted = Path.Combine(folder, "raster.pdf");
                await using (var output = File.Create(converted))
                    PwgRaster.ToPdf(input, output);
                await using var pdf = File.OpenRead(converted);
                kind = DocumentKind.Pdf;
                path = await store.SaveAsync(pdf, kind, ct);
            }
            else
            {
                // O tipo declarado costuma ser application/octet-stream: vale a assinatura.
                var detected = new[] { ".pdf", ".jpg", ".png" }
                    .Select(extension => FileValidator.Detect("x" + extension, header.AsSpan(0, read)))
                    .FirstOrDefault(k => k is not null);
                if (detected is not { } known)
                {
                    _jobs.TryRemove(entry.Id, out _);
                    return Reply(request, FormatNotSupported);
                }
                kind = known;
                path = await store.SaveAsync(input, kind, ct);
            }

            entry.Job = queue.TryEnqueue(new PrintRequest(path, kind, entry.Printer, entry.Copies, entry.Name));
            if (entry.Job is null)
            {
                store.Delete(path);
                _jobs.TryRemove(entry.Id, out _);
                return Reply(request, Busy);
            }
            logger.LogInformation("Trabalho IPP {Id} recebido: {Kind}, {Size} bytes", entry.Id, kind, input.Length);
            return JobReply(request, entry, uri);
        }
        catch (PrintException ex)
        {
            logger.LogWarning("Trabalho IPP {Id} recusado: {Message}", entry.Id, ex.Message);
            _jobs.TryRemove(entry.Id, out _);
            return Reply(request, FormatNotSupported);
        }
        finally
        {
            store.DeleteWorkFolder(folder);
        }
    }

    private Entry? FindJob(IppMessage request)
    {
        var id = request.GetInt("job-id")
            ?? (int.TryParse(request.GetString("job-uri")?.Split('/')[^1], out var parsed) ? parsed : 0);
        return _jobs.GetValueOrDefault(id);
    }

    private static string Clean(string? name)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).Take(120).ToArray());
        return clean.Length > 0 ? clean : "Documento";
    }

    private static int State(Entry entry) => entry.Canceled ? 7 : entry.Job?.Status switch
    {
        null => 3,
        JobStates.Queued => 3,
        JobStates.Processing => 5,
        JobStates.Submitted => 9,
        _ => 8
    };

    private static IppMessage Reply(IppMessage request, short status)
    {
        var response = new IppMessage
        {
            Major = request.Major is 1 or 2 ? request.Major : (byte)1,
            Minor = request.Minor,
            Code = status,
            RequestId = request.RequestId
        };
        response.Group(Tag.Operation)
            .Add(Tag.Charset, "attributes-charset", "utf-8")
            .Add(Tag.Language, "attributes-natural-language", "pt-br");
        return response;
    }

    private IppMessage JobReply(IppMessage request, Entry entry, string uri)
    {
        var response = Reply(request, Ok);
        AddJob(response, entry, uri);
        return response;
    }

    private void AddJob(IppMessage response, Entry entry, string uri)
    {
        var state = State(entry);
        response.Group(Tag.Job)
            .Add(Tag.Integer, "job-id", entry.Id)
            .Add(Tag.Uri, "job-uri", $"{uri}/{entry.Id}")
            .Add(Tag.Uri, "job-printer-uri", uri)
            .Add(Tag.Name, "job-name", entry.Name)
            .Add(Tag.Enum, "job-state", state)
            .Add(Tag.Keyword, "job-state-reasons", state switch
            {
                7 => "job-canceled-by-user",
                8 => "aborted-by-system",
                9 => "job-completed-successfully",
                _ => "none"
            })
            .Add(Tag.Integer, "job-printer-up-time", UpTime);
    }

    private int UpTime => (int)(DateTime.UtcNow - _started).TotalSeconds + 1;

    private IppMessage Describe(IppMessage request, string printer, string uri)
    {
        static IppAttribute Member(byte tag, string name, object value) => new(tag, name, [value]);
        static IppCollection Size(int x, int y) => new(Member(Tag.Integer, "x-dimension", x), Member(Tag.Integer, "y-dimension", y));
        static IppCollection Media(int x, int y) => new(
            Member(Tag.BeginCollection, "media-size", Size(x, y)),
            Member(Tag.Integer, "media-top-margin", 300),
            Member(Tag.Integer, "media-bottom-margin", 300),
            Member(Tag.Integer, "media-left-margin", 300),
            Member(Tag.Integer, "media-right-margin", 300),
            Member(Tag.Keyword, "media-source", "auto"),
            Member(Tag.Keyword, "media-type", "stationery"));

        var uuid = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName + "|" + printer))[..16]);
        var response = Reply(request, Ok);
        response.Group(Tag.Printer)
            .Add(Tag.Uri, "printer-uri-supported", uri)
            .Add(Tag.Keyword, "uri-authentication-supported", "none")
            .Add(Tag.Keyword, "uri-security-supported", "none")
            .Add(Tag.Name, "printer-name", "RemotePrint")
            .Add(Tag.Text, "printer-info", $"RemotePrint - {printer}")
            .Add(Tag.Text, "printer-location", Environment.MachineName)
            .Add(Tag.Text, "printer-make-and-model", "RemotePrint IPP")
            .Add(Tag.Text, "printer-device-id", "MFG:RemotePrint;MDL:IPP;CMD:PDF,URF,PWGRaster,JPEG;")
            .Add(Tag.Uri, "printer-uuid", $"urn:uuid:{uuid}")
            .Add(Tag.Uri, "printer-more-info", uri.Replace("ipp://", "http://"))
            .Add(Tag.Enum, "printer-state", queue.Recent(20).Any(j => j.Status == JobStates.Processing) ? 4 : 3)
            .Add(Tag.Keyword, "printer-state-reasons", "none")
            .Add(Tag.Boolean, "printer-is-accepting-jobs", true)
            .Add(Tag.Integer, "queued-job-count", queue.Recent(100).Count(j => j.Status is JobStates.Queued or JobStates.Processing))
            .Add(Tag.Integer, "printer-up-time", UpTime)
            .Add(Tag.Keyword, "ipp-versions-supported", "1.1", "2.0")
            .Add(Tag.Keyword, "ipp-features-supported", "ipp-everywhere")
            .Add(Tag.Enum, "operations-supported", 0x02, 0x04, 0x05, 0x06, 0x08, 0x09, 0x0A, 0x0B, 0x3B, 0x3C)
            .Add(Tag.Boolean, "multiple-document-jobs-supported", false)
            .Add(Tag.Integer, "multiple-operation-time-out", 120)
            .Add(Tag.Charset, "charset-configured", "utf-8")
            .Add(Tag.Charset, "charset-supported", "utf-8")
            .Add(Tag.Language, "natural-language-configured", "pt-br")
            .Add(Tag.Language, "generated-natural-language-supported", "pt-br")
            .Add(Tag.Mime, "document-format-default", "application/octet-stream")
            .Add(Tag.Mime, "document-format-supported", "application/octet-stream", "application/pdf", "image/urf", "image/pwg-raster", "image/jpeg")
            // Sem este atributo o macOS não oferece o driver AirPrint na tela "Adicionar impressora".
            .Add(Tag.Keyword, "urf-supported", "V1.4", "CP1", "W8", "SRGB24", "RS300", "IS1", "MT1", "OB9", "PQ4")
            .Add(Tag.Keyword, "compression-supported", "none")
            .Add(Tag.Keyword, "pdl-override-supported", "attempted")
            .Add(Tag.Keyword, "job-creation-attributes-supported", "copies", "media", "media-col", "sides", "print-color-mode", "print-quality")
            .Add(Tag.Keyword, "which-jobs-supported", "completed", "not-completed")
            .Add(Tag.Integer, "copies-default", 1)
            .Add(Tag.Range, "copies-supported", (1, Math.Max(1, printing.Value.MaxCopies)))
            .Add(Tag.Keyword, "media-default", "iso_a4_210x297mm")
            .Add(Tag.Keyword, "media-ready", "iso_a4_210x297mm")
            .Add(Tag.Keyword, "media-supported", "iso_a4_210x297mm", "na_letter_8.5x11in")
            .Add(Tag.BeginCollection, "media-col-default", Media(21000, 29700))
            .Add(Tag.BeginCollection, "media-col-ready", Media(21000, 29700))
            .Add(Tag.BeginCollection, "media-col-database", Media(21000, 29700), Media(21590, 27940))
            .Add(Tag.BeginCollection, "media-size-supported", Size(21000, 29700), Size(21590, 27940))
            .Add(Tag.Keyword, "media-col-supported", "media-size", "media-top-margin", "media-bottom-margin",
                "media-left-margin", "media-right-margin", "media-source", "media-type")
            .Add(Tag.Keyword, "media-source-supported", "auto")
            .Add(Tag.Keyword, "media-type-supported", "stationery")
            .Add(Tag.Integer, "media-top-margin-supported", 300)
            .Add(Tag.Integer, "media-bottom-margin-supported", 300)
            .Add(Tag.Integer, "media-left-margin-supported", 300)
            .Add(Tag.Integer, "media-right-margin-supported", 300)
            .Add(Tag.Keyword, "sides-default", "one-sided")
            .Add(Tag.Keyword, "sides-supported", "one-sided")
            .Add(Tag.Boolean, "color-supported", true)
            .Add(Tag.Keyword, "print-color-mode-default", "color")
            .Add(Tag.Keyword, "print-color-mode-supported", "auto", "color", "monochrome")
            .Add(Tag.Enum, "print-quality-default", 4)
            .Add(Tag.Enum, "print-quality-supported", 4)
            .Add(Tag.Enum, "orientation-requested-default", 3)
            .Add(Tag.Enum, "orientation-requested-supported", 3, 4)
            .Add(Tag.Enum, "finishings-default", 3)
            .Add(Tag.Enum, "finishings-supported", 3)
            .Add(Tag.Keyword, "output-bin-default", "face-down")
            .Add(Tag.Keyword, "output-bin-supported", "face-down")
            .Add(Tag.Resolution, "printer-resolution-default", new Resolution(300))
            .Add(Tag.Resolution, "printer-resolution-supported", new Resolution(300))
            .Add(Tag.Resolution, "pwg-raster-document-resolution-supported", new Resolution(300))
            .Add(Tag.Keyword, "pwg-raster-document-type-supported", "sgray_8", "srgb_8")
            .Add(Tag.Keyword, "pwg-raster-document-sheet-back", "normal");
        return response;
    }
}
