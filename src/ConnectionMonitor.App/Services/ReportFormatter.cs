using System.Text;
using ConnectionMonitor.App.Localization;
using ConnectionMonitor.App.ViewModels;
using ConnectionMonitor.Contracts;

namespace ConnectionMonitor.App.Services;

/// <summary>
/// Impagina un <see cref="Report"/> come testo semplice, nella lingua corrente, con colonne allineate:
/// si legge bene in Blocco note e si può allegare così com'è (es. a un reclamo al provider).
/// </summary>
public static class ReportFormatter
{
    private const string Rule = "------------------------------------------------------------------------------------------";

    public static string Format(Report report)
    {
        var text = new StringBuilder();
        var from = report.From.ToDateTimeOffset();
        var to = report.To.ToDateTimeOffset();

        text.AppendLine(Loc.T("Report_Title"));
        text.AppendLine(Rule);
        Field(text, Loc.T("Report_Period"), $"{DateTime(from)} - {DateTime(to)}");
        Field(text, Loc.T("Report_Generated"), DateTime(report.GeneratedAt.ToDateTimeOffset()));

        Section(text, Loc.T("Report_PathSection"));
        if (StatusTexts.DescribePath(report.Path) is { Length: > 0 } path)
        {
            text.AppendLine($"  {path}");
        }

        if (StatusTexts.DescribeDns(report.Dns).Text is { Length: > 0 } dns)
        {
            text.AppendLine($"  {dns}");
        }

        Section(text, Loc.T("Report_Availability"));
        var monitored = report.Monitored.ToTimeSpan();
        Field(text, Loc.T("Report_Monitored"),
            Loc.F("Report_MonitoredOf", StatusTexts.FormatDuration(monitored), StatusTexts.FormatDuration(to - from)));
        Field(text, Loc.T("Report_Uptime"), Percent(report.UptimePercent, decimals: 2));
        Field(text, Loc.T("Report_Downtime"), StatusTexts.FormatDuration(report.Downtime.ToTimeSpan()));
        Field(text, Loc.T("Report_OutageCount"), report.Outages.Count.ToString(Loc.Culture));
        text.AppendLine($"  {Loc.T("Report_MonitoredNote")}");

        Section(text, Loc.T("Report_Outages"));
        if (report.Outages.Count == 0)
        {
            text.AppendLine($"  {Loc.T("Report_None")}");
        }
        else
        {
            Table(
                text,
                [Loc.T("Report_Start"), Loc.T("Report_End"), Loc.T("Report_Duration"), Loc.T("Report_Cause")],
                report.Outages.Select(o =>
                {
                    var start = o.Start.ToDateTimeOffset();
                    var end = o.End?.ToDateTimeOffset();
                    return new[]
                    {
                        DateTime(start, seconds: true),
                        end is { } e ? DateTime(e, seconds: true) : Loc.T("Report_Ongoing"),
                        StatusTexts.FormatDuration((end ?? to) - start),
                        StatusTexts.ShortFault(o.Cause),
                    };
                }),
                rightAligned: []);
        }

        Section(text, Loc.T("Report_Targets"));
        Table(
            text,
            [
                Loc.T("Report_Name"), Loc.T("Report_Type"), Loc.T("Report_Checks"), Loc.T("Report_Failures"),
                Loc.T("Report_Loss"), Loc.T("Report_Avg"), Loc.T("Report_Min"), Loc.T("Report_Max"), Loc.T("Report_Jitter"),
            ],
            OrderedTargets(report).Select(t => new[]
            {
                t.Target,
                t.Kind,
                t.Samples.ToString(Loc.Culture),
                t.Failures.ToString(Loc.Culture),
                Percent(t.Samples > 0 ? 100.0 * t.Failures / t.Samples : null, decimals: 2),
                Number(t.AvgLatencyMs),
                Number(t.MinLatencyMs),
                Number(t.MaxLatencyMs),
                Number(t.JitterMs),
            }),
            rightAligned: [2, 3, 4, 5, 6, 7, 8]);

        var withPhases = OrderedTargets(report).Where(t => t.AvgPhases is not null).ToList();
        if (withPhases.Count > 0)
        {
            Section(text, Loc.T("Report_Phases"));
            Table(
                text,
                [Loc.T("Report_Name"), "DNS", "TCP", "TLS", Loc.T("Phase_Response")],
                withPhases.Select(t => new[]
                {
                    t.Target,
                    Number(t.AvgPhases.DnsMs),
                    Number(t.AvgPhases.ConnectMs),
                    Number(t.AvgPhases.TlsMs),
                    Number(t.AvgPhases.ResponseMs),
                }),
                rightAligned: [1, 2, 3, 4]);
        }

        if (report.Days.Count > 1)
        {
            Section(text, Loc.T("Report_Days"));
            Table(
                text,
                [
                    Loc.T("Report_Day"), Loc.T("Report_Monitored"), Loc.T("Report_Uptime"),
                    Loc.T("Report_OutageCount"), Loc.T("Report_AvgPing"), Loc.T("Report_Loss"),
                ],
                report.Days.Select(d =>
                {
                    var monitoredDay = d.Monitored.ToTimeSpan();
                    var hasData = monitoredDay > TimeSpan.Zero;
                    return new[]
                    {
                        d.Day.ToDateTimeOffset().ToLocalTime().ToString("ddd dd/MM", Loc.Culture),
                        hasData ? StatusTexts.FormatDuration(monitoredDay) : Loc.T("Report_NoData"),
                        hasData ? Percent(d.UptimePercent, decimals: 2) : "",
                        hasData ? d.Outages.ToString(Loc.Culture) : "",
                        hasData && d.AvgPingMs is { } ping ? $"{Number(ping)} ms" : "",
                        hasData ? Percent(d.LossPercent, decimals: 2) : "",
                    };
                }),
                rightAligned: [1, 2, 3, 4, 5]);
        }

        text.AppendLine();
        text.AppendLine(Rule);
        text.AppendLine(Loc.T("Report_Footer"));
        return text.ToString();
    }

    /// <summary>Lungo il percorso: router, provider, poi i target su Internet in ordine alfabetico.</summary>
    private static IEnumerable<TargetReport> OrderedTargets(Report report) =>
        report.Targets.OrderBy(t => t.Role switch { "Gateway" => 0, "Isp" => 1, _ => 2 }).ThenBy(t => t.Target);

    private static void Section(StringBuilder text, string title)
    {
        text.AppendLine();
        text.AppendLine(title);
    }

    private static void Field(StringBuilder text, string label, string value) =>
        text.AppendLine($"  {(label + ":").PadRight(20)} {value}");

    /// <summary>Tabella con colonne larghe quanto il testo più lungo; i numeri allineati a destra.</summary>
    private static void Table(
        StringBuilder text, string[] headers, IEnumerable<string[]> rows, IReadOnlyCollection<int> rightAligned)
    {
        var all = rows.ToList();
        var widths = headers.Select((h, i) => all.Select(r => r[i].Length).Prepend(h.Length).Max()).ToArray();

        string Line(string[] cells) => "  " + string.Join(
            "  ",
            cells.Select((c, i) => rightAligned.Contains(i) ? c.PadLeft(widths[i]) : c.PadRight(widths[i]))).TrimEnd();

        text.AppendLine(Line(headers));
        text.AppendLine("  " + string.Join("  ", widths.Select(w => new string('-', w))));
        foreach (var row in all)
        {
            text.AppendLine(Line(row));
        }
    }

    private static string DateTime(DateTimeOffset t, bool seconds = false) =>
        t.ToLocalTime().ToString(seconds ? "dd/MM/yyyy HH:mm:ss" : "dd/MM/yyyy HH:mm", Loc.Culture);

    private static string Number(double? value) =>
        value is { } v ? v.ToString("0.0", Loc.Culture) : "-";

    private static string Percent(double? value, int decimals) =>
        value is { } v ? v.ToString(decimals == 2 ? "0.00" : "0.0", Loc.Culture) + " %" : Loc.T("Report_NoData");
}
