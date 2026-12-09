namespace CampusConnect.Models;

public sealed class SecuritySettings
{
    public bool RequireHttpsCookies { get; set; } = false;
    public bool EnableHttpsRedirection { get; set; } = false;
    public List<string> KnownProxies { get; set; } = [];
}
