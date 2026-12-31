using System.Runtime.CompilerServices;
using System.Security.Principal;

namespace AlongDesk;

internal static class Administrator
{
    // A direct "dotnet program.dll" launch does not use the executable's UAC manifest.
    [ModuleInitializer]
    internal static void Require()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return;
        Console.Error.WriteLine("AlongDesk requires administrator privileges. Run the calling process as administrator.");
        Environment.Exit(740); // ERROR_ELEVATION_REQUIRED
    }
}
