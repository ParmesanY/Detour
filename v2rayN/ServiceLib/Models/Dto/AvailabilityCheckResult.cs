namespace ServiceLib.Models.Dto;

public sealed record AvailabilityCheckResult(int Time, string Ip)
{
    public string? GetValidIp() => !string.IsNullOrWhiteSpace(Ip) && Ip != Global.None
        && IPAddress.TryParse(Ip.AsSpan(Ip.LastIndexOf(' ') + 1), out _) ? Ip : null;
}
