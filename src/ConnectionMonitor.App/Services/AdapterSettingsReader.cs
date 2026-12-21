using System.Management;
using ConnectionMonitor.Core.Diagnostics;

namespace ConnectionMonitor.App.Services;

/// <summary>
/// Legge da Windows (WMI, namespace root\StandardCimv2) le schede di rete fisiche e le loro impostazioni avanzate,
/// le stesse della scheda "Avanzate" in Gestione dispositivi. Sola lettura, non servono privilegi di amministratore.
/// </summary>
public static class AdapterSettingsReader
{
    /// <summary>MediaConnectState di MSFT_NetAdapter: 1 = collegata.</summary>
    private const uint Connected = 1;

    /// <summary>NdisPhysicalMedium di MSFT_NetAdapter: 9 = Wi-Fi (Native 802.11).</summary>
    private const uint NativeWireless = 9;

    public static IReadOnlyList<NetworkAdapter> Read()
    {
        var scope = new ManagementScope(@"root\StandardCimv2");
        scope.Connect();

        // Le impostazioni di tutte le schede in una volta, raggruppate per nome della scheda.
        var settingsByAdapter = Query(
                scope,
                "SELECT Name, DisplayName, DisplayValue, RegistryKeyword, RegistryValue, ValidRegistryValues, " +
                "ValidDisplayValues FROM MSFT_NetAdapterAdvancedPropertySettingData")
            .Select(o => (Adapter: o["Name"] as string ?? "", Setting: ToSetting(o)))
            .Where(s => s.Setting is not null)
            .GroupBy(s => s.Adapter)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<AdapterSetting>)g.Select(s => s.Setting!).ToList());

        // ConnectorPresent = solo schede fisiche (niente VPN, Hyper-V, loopback…).
        return Query(
                scope,
                "SELECT Name, InterfaceDescription, MediaConnectState, Speed, NdisPhysicalMedium " +
                "FROM MSFT_NetAdapter WHERE ConnectorPresent = TRUE")
            .Select(o =>
            {
                var name = o["Name"] as string ?? "";
                return new NetworkAdapter(
                    name,
                    o["InterfaceDescription"] as string ?? "",
                    IsWireless: Convert.ToUInt32(o["NdisPhysicalMedium"] ?? 0u, System.Globalization.CultureInfo.InvariantCulture) == NativeWireless,
                    IsConnected: Convert.ToUInt32(o["MediaConnectState"] ?? 0u, System.Globalization.CultureInfo.InvariantCulture) == Connected,
                    LinkSpeedBitsPerSecond: (long)Convert.ToUInt64(o["Speed"] ?? 0ul, System.Globalization.CultureInfo.InvariantCulture),
                    settingsByAdapter.GetValueOrDefault(name) ?? []);
            })
            .ToList();
    }

    private static AdapterSetting? ToSetting(ManagementBaseObject o)
    {
        // Le impostazioni senza chiave del registro (rare) non si possono riconoscere: si ignorano.
        if (o["RegistryKeyword"] is not string keyword || keyword.Length == 0)
        {
            return null;
        }

        return new AdapterSetting(
            keyword,
            o["DisplayName"] as string ?? keyword,
            (o["RegistryValue"] as string[])?.FirstOrDefault() ?? "",
            o["DisplayValue"] as string ?? "",
            o["ValidRegistryValues"] as string[] ?? [],
            o["ValidDisplayValues"] as string[] ?? []);
    }

    private static List<ManagementBaseObject> Query(ManagementScope scope, string wql)
    {
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql));
        return searcher.Get().Cast<ManagementBaseObject>().ToList();
    }
}
