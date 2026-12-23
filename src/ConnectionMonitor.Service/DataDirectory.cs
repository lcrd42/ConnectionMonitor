using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ConnectionMonitor.Service;

/// <summary>
/// Cartella dei dati del servizio installato (%ProgramData%\ConnectionMonitor). Con i permessi predefiniti di
/// ProgramData ogni utente potrebbe leggere lo storico e crearvi file o collegamenti, dirottando altrove le
/// scritture fatte dal servizio con i privilegi di sistema: qui l'accesso resta solo a sistema e amministratori.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DataDirectory
{
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>Da chiamare prima di aprire log e database.</summary>
    public static void Secure()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ConnectionMonitor");

        // Prima la cartella principale: da qui in poi nessun altro può aggiungervi nulla.
        SecureDirectory(root);
        SecureDirectory(Path.Combine(root, "logs"));
    }

    private static void SecureDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            directory.Delete(); // un collegamento verso un'altra cartella: si toglie solo il collegamento
        }

        directory.Create();

        var security = new DirectorySecurity();
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { LocalSystem, Administrators })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        directory.SetAccessControl(security);

        // I file già presenti tornano ai soli permessi della cartella, anche se li aveva creati un altro utente.
        foreach (var file in directory.EnumerateFiles())
        {
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                file.Delete();
                continue;
            }

            var inherited = new FileSecurity();
            inherited.SetOwner(Administrators);
            inherited.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            file.SetAccessControl(inherited);
        }
    }
}
