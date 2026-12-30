using System;
using System.IO;
using System.Runtime.CompilerServices;
using TmDq.Core;

namespace TmDq.App.Models.Processing;

/// <summary>Where the application finds tmdq_core.dll, and loading it once.</summary>
public static class NativeCore
{
    /// <summary>tmdq_core.dll beside the application (the build and the packages put it there; it is kept out of the
    /// single-file bundle, because a native library has to be on disk to load), or, in a build that runs from IL (the
    /// tests, a developer's), TMDQ_CORE_DLL if set. The release is compiled ahead of time and never reads it: the
    /// variable would have the signed application load any DLL it names.</summary>
    public static string DllPath() => DllPath(Environment.GetEnvironmentVariable("TMDQ_CORE_DLL"),
                                              runsFromIl: RuntimeFeature.IsDynamicCodeSupported);

    /// <summary>The path above, given what the variable holds and whether this build runs from IL.</summary>
    public static string DllPath(string? fromEnv, bool runsFromIl) =>
        runsFromIl && !string.IsNullOrEmpty(fromEnv)
            ? fromEnv
            : Path.Combine(AppContext.BaseDirectory, "tmdq_core.dll");

    /// <summary>Loads and verifies the DLL; a second call does nothing.</summary>
    /// <exception cref="FileNotFoundException">There is no tmdq_core.dll where it should be.</exception>
    public static void EnsureLoaded() => Library.Load(DllPath());
}
