namespace ServiceLib.Models.Configs;

/// <summary>The browser extension's local server (<see cref="BrowserBridgeManager" />).</summary>
public class BrowserBridgeItem
{
    /// <summary>Off by default: nothing listens until the user turns it on.</summary>
    public bool Enabled { get; set; }

    public int Port { get; set; } = BrowserBridgeManager.DefaultPort;

    /// <summary>Pairing code the extension sends as "Authorization: Bearer"; made on first start.</summary>
    public string? Token { get; set; }
}
