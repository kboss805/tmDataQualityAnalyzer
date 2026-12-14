using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TmDq.Core.Tests;

/// <summary>Where the DLL and the committed recordings are, and a one-time load of the DLL.</summary>
internal static class Env
{
    private static readonly object s_lock = new();
    private static bool s_loaded;

    public static string RepoRoot => RepoPaths.Root;

    [DllImport("kernel32")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetACP();

    public static uint ActiveCodePage => GetACP();

    /// <summary>Loads tmdq_core.dll once per process. Call at the start of any test that uses the library.</summary>
    public static void EnsureLoaded()
    {
        lock (s_lock)
        {
            if (s_loaded)
            {
                return;
            }
            Library.Load(DllPath());
            s_loaded = true;
        }
    }

    /// <summary>TMDQ_CORE_DLL if set, else the Release build, else the Debug one.</summary>
    public static string DllPath()
    {
        string? fromEnv = Environment.GetEnvironmentVariable("TMDQ_CORE_DLL");
        if (!string.IsNullOrEmpty(fromEnv))
        {
            return fromEnv;
        }

        foreach (string config in new[] { "Release", "Debug" })
        {
            string candidate = Path.Combine(RepoRoot, "out", config, "tmdq_core.dll");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        throw new FileNotFoundException(
            "tmdq_core.dll has not been built: run eng\\build_core_dll.ps1 (or set TMDQ_CORE_DLL)");
    }

    /// <summary>A committed recording under tests/data.</summary>
    public static string Recording(string name) => RepoPaths.Recording(name);

    public static string Prn => RepoPaths.Prn;
    public static string StepCal => RepoPaths.StepCal;
    public static string Trc => RepoPaths.Trc;
    public static string AntennaLog => RepoPaths.AntennaLog;
}
