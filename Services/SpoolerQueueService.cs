using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RemotePrintServer.Services;

public sealed record SpoolerJob(int Id, int Position, string Document, string Status, int TotalPages, int PagesPrinted);

public interface ISpoolerQueue
{
    IReadOnlyList<SpoolerJob> List(string printerName);
}

/// <summary>Lê a fila do Windows (todos os trabalhos da impressora, não só os deste servidor).</summary>
public sealed class WindowsSpoolerQueue : ISpoolerQueue
{
    private const int MaxJobs = 50;

    public IReadOnlyList<SpoolerJob> List(string printerName)
    {
        if (!OpenPrinter(printerName, out var printer, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var buffer = IntPtr.Zero;
        try
        {
            // A primeira chamada só informa o tamanho; a fila pode crescer entre as duas.
            EnumJobs(printer, 0, MaxJobs, 1, IntPtr.Zero, 0, out var needed, out _);
            if (needed == 0) return [];

            buffer = Marshal.AllocHGlobal(needed);
            if (!EnumJobs(printer, 0, MaxJobs, 1, buffer, needed, out _, out var count))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var size = Marshal.SizeOf<JobInfo1>();
            var jobs = new List<SpoolerJob>(count);
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<JobInfo1>(buffer + i * size);
                jobs.Add(new SpoolerJob(info.JobId, info.Position,
                    Marshal.PtrToStringUni(info.Document) ?? "(sem nome)",
                    Describe(info.Status), info.TotalPages, info.PagesPrinted));
            }
            return jobs;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            ClosePrinter(printer);
        }
    }

    /// <summary>Traduz os bits JOB_STATUS_* do spooler.</summary>
    public static string Describe(int status)
    {
        (int Flag, string Text)[] states =
        [
            (0x0002, "Erro"), (0x0040, "Sem papel"), (0x0020, "Impressora offline"),
            (0x0400, "Requer atenção"), (0x0200, "Bloqueado"), (0x0001, "Pausado"),
            (0x0004, "Excluindo"), (0x0100, "Excluído"), (0x0080, "Concluído"),
            (0x1000, "Concluído"), (0x0010, "Imprimindo"), (0x2000, "Enviado à impressora"),
            (0x0008, "Preparando")
        ];
        foreach (var (flag, text) in states)
            if ((status & flag) != 0) return text;
        return "Na fila";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobInfo1
    {
        public int JobId;
        public IntPtr PrinterName, MachineName, UserName, Document, DataType, StatusText;
        public int Status, Priority, Position, TotalPages, PagesPrinted;
        public short Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string name, out IntPtr printer, IntPtr defaults);

    [DllImport("winspool.drv", EntryPoint = "EnumJobsW", SetLastError = true)]
    private static extern bool EnumJobs(IntPtr printer, int first, int count, int level,
        IntPtr buffer, int size, out int needed, out int returned);

    [DllImport("winspool.drv")]
    private static extern bool ClosePrinter(IntPtr printer);
}
