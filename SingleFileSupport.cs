using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace TenantLens;

internal static class SingleFileSupport
{
    // A single-file app is unpacked to a temporary folder at startup. Windows App SDK looks for the
    // interface resources next to the .exe unless these variables point it to that folder.
    [ModuleInitializer]
    internal static void Initialize()
    {
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
        Environment.SetEnvironmentVariable(
            "MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY_PID", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
    }
}
