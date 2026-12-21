using ConnectionMonitor.App.Localization;
using ConnectionMonitor.Contracts;

namespace ConnectionMonitor.App.ViewModels;

/// <summary>Testi su stato, percorso, DNS e durate, condivisi da dashboard e report.</summary>
public static class StatusTexts
{
    /// <summary>Frase completa sulla posizione del guasto, per lo stato e le notifiche.</summary>
    public static string DescribeFault(FaultLocation fault) => fault switch
    {
        FaultLocation.LocalNetwork => Loc.T("Fault_LocalNetwork"),
        FaultLocation.Isp => Loc.T("Fault_Isp"),
        FaultLocation.Internet => Loc.T("Fault_Internet"),
        _ => "",
    };

    /// <summary>Versione breve, per l'elenco delle interruzioni.</summary>
    public static string ShortFault(FaultLocation fault) => fault switch
    {
        FaultLocation.LocalNetwork => Loc.T("FaultShort_LocalNetwork"),
        FaultLocation.Isp => Loc.T("FaultShort_Isp"),
        FaultLocation.Internet => Loc.T("FaultShort_Internet"),
        _ => "",
    };

    public static (string Text, bool Intercepted) DescribeDns(DnsCheck? dns)
    {
        if (dns is null)
        {
            return ("", false);
        }

        var intercepted = dns.Resolvers.Where(r => r.Intercepted).Select(r => r.Target).ToList();
        if (intercepted.Count > 0)
        {
            var key = intercepted.Count == 1 ? "Dns_InterceptedOne" : "Dns_InterceptedMany";
            return (Loc.F(key, string.Join(", ", intercepted)), true);
        }

        var text = dns.BogonRedirected
            ? Loc.T("Dns_BogonRedirected") + (dns.BogonResolver.Length > 0 ? Loc.F("Dns_BogonResolver", dns.BogonResolver) : "")
            : Loc.T("Dns_Clean");
        return (text, false);
    }

    public static string DescribePath(NetworkPath? path)
    {
        if (path is null || path.Gateway.Length == 0)
        {
            return path is null ? "" : Loc.T("Path_NoRouter");
        }

        var isp = path.Isp.Length > 0 ? Loc.F("Path_Provider", path.Isp) : "";
        return Loc.F("Path_Format", path.Gateway, isp);
    }

    public static string JoinSentences(string first, string second) =>
        second.Length == 0 ? first : $"{first}. {second}";

    public static string FormatTime(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm:ss", Loc.Culture);

    public static string FormatDuration(TimeSpan d) => d.TotalHours >= 1
        ? $"{(int)d.TotalHours} h {d.Minutes} min"
        : d.TotalMinutes >= 1
            ? $"{(int)d.TotalMinutes} min {d.Seconds} s"
            : $"{Math.Max(0, d.Seconds)} s";
}
