using System;
using System.IO;
using TmDq.Core.Tests;

namespace TmDq.App.Tests;

/// <summary>Paths in the repository the tests read: the folder holding tmdq.sln, found by walking up from the
/// test executable, and the build output of the application next to this project's.</summary>
internal static class Repo
{
    public static string Root => RepoPaths.Root;

    public static string File(string relative) => RepoPaths.File(relative);

    /// <summary>A .NET project's folder: a test project's under tests\, any other under src\.</summary>
    public static string Project(string name) =>
        Path.Combine(Root, name.EndsWith(".Tests", StringComparison.Ordinal) ? "tests" : "src", name);

    /// <summary>A committed recording under tests/data (a missing one fails, never skips).</summary>
    public static string Recording(string name) => RepoPaths.Recording(name);

    public static string Prn => RepoPaths.Prn;
    public static string StepCal => RepoPaths.StepCal;
    public static string AntennaLog => RepoPaths.AntennaLog;
    public static string Prn11Toml => RepoPaths.Prn11Toml;
    public static string RasaToml => RepoPaths.RasaToml;

    /// <summary>The synthetic DQE recording: channels 2 to 5 DQE frames in PCM Format 1 throughput (channel 3's payload
    /// 1024 bits).</summary>
    public static string DqeSynthetic => RepoPaths.Recording("dqe_synthetic.ch10");

    /// <summary>A lab recording of a receiver's own DQE (channel 14) beside the same link without it (channel 13),
    /// faded down and back up: local, never committed; a test that reads it skips without it.</summary>
    public static string DqeLab => Path.Combine(Root, "tests", "data", "PRN-15, 5.0M DQE.ch10");

    /// <summary>A template file under tests/TmDq.App.Tests/Templates (a missing one fails, never skips).</summary>
    public static string Template(string name) => File(Path.Combine("tests", "TmDq.App.Tests", "Templates", name));

    /// <summary>The application's output folder for the configuration these tests were built in:
    /// tests\TmDq.App.Tests\bin\Release\net10.0 becomes src\TmDq.App\bin\Release\net10.0.</summary>
    public static string AppOutput
    {
        get
        {
            var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            string framework = here.Name, configuration = here.Parent!.Name;
            return Path.Combine(Root, "src", "TmDq.App", "bin", configuration, framework);
        }
    }
}
