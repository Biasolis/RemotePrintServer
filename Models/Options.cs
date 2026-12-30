namespace RemotePrintServer.Models;

public sealed class ServerOptions
{
    public int Port { get; set; } = 5000;
    public int MaxUploadSizeMB { get; set; } = 25;
    public long MaxUploadBytes => MaxUploadSizeMB * 1024L * 1024L;
}

public sealed class PrintingOptions
{
    public string DefaultPrinter { get; set; } = "";
    public int MaxCopies { get; set; } = 10;
    public int TimeoutSeconds { get; set; } = 120;
    public string SumatraPdfPath { get; set; } = @"C:\Tools\SumatraPDF.exe";
    public string LibreOfficePath { get; set; } = @"C:\Program Files\LibreOffice\program\soffice.com";
    /// <summary>Aceita IPP sem chave nem senha de qualquer aparelho da rede local.</summary>
    public bool OpenIpp { get; set; }
    public int QueueCapacity { get; set; } = 20;
    public int ResponseWaitSeconds { get; set; } = 30;
    public int MaxImageMegapixels { get; set; } = 60;
}

public sealed class StorageOptions
{
    public string TempFolder { get; set; } = "App_Data/temp";
    public int MaxFileAgeMinutes { get; set; } = 60;
}

public sealed class SecurityOptions
{
    public bool RequireToken { get; set; } = true;
    public string AccessToken { get; set; } = "";
    public string TokenFile { get; set; } = "App_Data/access-token.txt";
    /// <summary>Redes extras em notação CIDR (ex.: "100.64.0.0/10" para VPN).</summary>
    public string[] AllowedNetworks { get; set; } = [];
}

public sealed class RateLimitOptions
{
    public int RequestsPerMinute { get; set; } = 240;
    public int PrintRequestsPerMinute { get; set; } = 60;
}
