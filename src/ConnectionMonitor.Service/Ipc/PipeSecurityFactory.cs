using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ConnectionMonitor.Service.Ipc;

[SupportedOSPlatform("windows")]
internal static class PipeSecurityFactory
{
    /// <summary>
    /// Il servizio gira come LocalSystem, l'app come utente normale: senza questi permessi l'app non
    /// potrebbe collegarsi. Gli utenti autenticati possono solo leggere/scrivere sulla pipe (l'API è in
    /// sola lettura) e solo da questo PC, non dalla rete; creare nuove istanze della pipe resta riservato al processo del servizio e agli admin.
    /// </summary>
    public static PipeSecurity Create()
    {
        var security = new PipeSecurity();

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        if (WindowsIdentity.GetCurrent().User is { } currentUser)
        {
            security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return security;
    }
}
