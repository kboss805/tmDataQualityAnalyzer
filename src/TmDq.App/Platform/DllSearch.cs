using System.Runtime.InteropServices;

namespace TmDq.App.Platform;

/// <summary>Where Windows looks for a DLL that is asked for by name alone.</summary>
public static class DllSearch
{
    private const uint ApplicationDir = 0x0200, System32 = 0x0800;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint directories);


    /// <summary>
    /// The application's folder and System32, and no other, for the rest of the process. Windows would otherwise go on
    /// to the current directory and PATH, and a recording opened by its file association makes the recording's folder
    /// the current one: a DLL lying there under the name of one that is missing would be loaded. It holds for the
    /// imports of a DLL loaded by its full path too, as the runtime loads the core.
    /// </summary>
    /// <returns>Whether Windows took it.</returns>
    public static bool Narrow() => SetDefaultDllDirectories(ApplicationDir | System32);
}
