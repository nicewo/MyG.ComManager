using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace MYG.UartComManager.Services;

/// <summary>Bir COM portu: adı + Windows'taki cihaz adı (ör. "USB-SERIAL CH340") ve USB kimliği.</summary>
public sealed record PortInfo(string Name, string? Description, string? Manufacturer, string? Vid, string? Pid)
{
    public string Display => Description is null ? Name : $"{Name}  ·  {Description}";

    public string? UsbId => Vid is null ? null : $"VID {Vid} · PID {Pid}";

    public string Detail => string.Join("  ·  ", new[] { Manufacturer, UsbId }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public string ShortDescription => Description ?? "Seri port";
}

public static partial class PortCatalog
{
    [GeneratedRegex(@"\((COM\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex ComInName();

    [GeneratedRegex(@"VID_([0-9A-F]{4}).*PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPid();

    /// <summary>
    /// COM portlarını listeler. Ad listesi SerialPort'tan (kayıt defteri) gelir; cihaz adı ve VID/PID WMI'dan eklenir.
    /// WMI cevap vermezse yalnız adlar döner. Arka planda çağırın (WMI yavaş olabilir).
    /// </summary>
    public static List<PortInfo> GetPorts()
    {
        var names = SerialPort.GetPortNames()
            .Select(n => n.Trim())
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var details = new Dictionary<string, PortInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, Manufacturer, PNPDeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
            searcher.Options.Timeout = TimeSpan.FromSeconds(3);
            foreach (var mo in searcher.Get().Cast<ManagementObject>())
            {
                using (mo)
                {
                    var name = mo["Name"] as string;
                    if (name is null) continue;
                    var m = ComInName().Match(name);
                    if (!m.Success) continue;
                    var com = m.Groups[1].Value.ToUpperInvariant();
                    var desc = name.Remove(m.Index, m.Length).Trim();
                    var vp = VidPid().Match(mo["PNPDeviceID"] as string ?? "");
                    details[com] = new PortInfo(com, desc.Length == 0 ? null : desc, mo["Manufacturer"] as string,
                        vp.Success ? vp.Groups[1].Value.ToUpperInvariant() : null,
                        vp.Success ? vp.Groups[2].Value.ToUpperInvariant() : null);
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // WMI kapalı / izin yok: yalnız port adlarıyla devam
        }

        foreach (var d in details.Keys)
        {
            if (!names.Contains(d, StringComparer.OrdinalIgnoreCase)) names.Add(d);
        }

        return names
            .Select(n => details.TryGetValue(n, out var info) ? info : new PortInfo(n.ToUpperInvariant(), null, null, null, null))
            .OrderBy(p => PortNumber(p.Name))
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int PortNumber(string name) =>
        name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(3), out var n) ? n : int.MaxValue;
}
