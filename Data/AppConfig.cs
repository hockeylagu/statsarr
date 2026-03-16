namespace Statsarr.Data;

public class AppConfig
{
    public int Id { get; set; }
    public string PlexUrl { get; set; } = string.Empty;
    public string PlexToken { get; set; } = string.Empty;
    public string RootScanFolder { get; set; } = string.Empty;
}
