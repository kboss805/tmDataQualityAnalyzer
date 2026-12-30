using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Platform;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>What the application does not take from its surroundings: a DLL from the current directory or from a
/// variable, a file on another machine it was not asked for, a name that rewrites the line it is in.</summary>
public sealed class SurroundingsTests
{
    // ---- the core's DLL ---------------------------------------------------------------------------------------------

    [Fact]
    public void OnlyABuildThatRunsFromIlTakesTheCoreFromTheVariable()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "tmdq_core.dll");
        Assert.Equal(@"C:\other\core.dll", NativeCore.DllPath(@"C:\other\core.dll", runsFromIl: true));
        Assert.Equal(beside, NativeCore.DllPath(@"C:\other\core.dll", runsFromIl: false));   // the release
        Assert.Equal(beside, NativeCore.DllPath("", runsFromIl: true));
        Assert.Equal(beside, NativeCore.DllPath(null, runsFromIl: true));
    }

    // ---- the DLL search ---------------------------------------------------------------------------------------------

    [Fact]
    public void NarrowingTheSearchIsTheFirstThingTheApplicationDoes()
    {
        string program = File.ReadAllText(Repo.File(Path.Combine("src", "TmDq.App", "Program.cs")));
        Assert.Matches(@"void Main\(string\[\] args\)\s*\{\s*(//[^\n]*\n\s*)*DllSearch\.Narrow\(\);", program);
    }

    [Fact]
    public async Task ADllInTheCurrentDirectoryOrOnPathIsNotLoaded()
    {
        // The search is the process's, so a child process of this executable narrows its own (DllSearchProbe).
        string folder = TempFiles.NewPath("dll-search");
        Directory.CreateDirectory(folder);
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.Environment[DllSearchProbe.FolderVariable] = folder;
            foreach (string a in new[] { "-class", typeof(DllSearchProbe).FullName!, "-explicit", "only", "-noColor" })
                start.ArgumentList.Add(a);
            using Process child = Process.Start(start)!;
            CancellationToken token = TestContext.Current.CancellationToken;
            Task<string> output = child.StandardOutput.ReadToEndAsync(token);
            Task<string> errors = child.StandardError.ReadToEndAsync(token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await child.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                child.Kill(entireProcessTree: true);
                Assert.Fail("the child process did not finish");
            }
            string text = await output + await errors;
            Assert.True(child.ExitCode == 0, text);
            Assert.Matches(new Regex(@"Total: 1, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0"), text);
        }
        finally
        {
            TempFiles.DeleteDirectory(folder, recursive: true);
        }
    }

    // ---- files on other machines ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"\\server\share\rx.toml", true)]
    [InlineData("//server/share/rx.toml", true)]
    [InlineData(@"/\server\share\rx.toml", true)]
    [InlineData(@"  \\server\share\rx.toml", true)]
    [InlineData(@"\\?\UNC\server\share\rx.toml", true)]
    [InlineData(@"\??\UNC\server\share\rx.toml", true)]
    [InlineData(@"\\.\UNC\server\share\rx.toml", true)]
    [InlineData(@"\\?\C:\settings\rx.toml", false)]
    [InlineData(@"\??\C:\settings\rx.toml", false)]
    [InlineData(@"C:\settings\rx.toml", false)]
    [InlineData(@"settings\rx.toml", false)]
    [InlineData(@"\settings\rx.toml", false)]
    [InlineData("", false)]
    public void AShareIsToldByItsPathAlone(string path, bool share)
    {
        Assert.Equal(share, NetworkPaths.IsShare(path));
        if (share) Assert.True(NetworkPaths.IsRemote(path));
    }

    [Fact]
    public void ThisMachinesDriveIsNotRemote()
    {
        Assert.False(NetworkPaths.IsRemote(Path.Combine(Environment.SystemDirectory, "version.dll")));
        Assert.False(NetworkPaths.IsRemote("relative.ch10"));
        Assert.False(NetworkPaths.IsRemote(""));
    }

    // ---- the log ----------------------------------------------------------------------------------------------------

    [Fact]
    public void ANameCannotHideOrReorderTheLogLineItIsIn()
    {
        Assert.Equal("a\uFFFDb\uFFFDc", SessionLog.Printable("a\u001Bb\u202Ec"));
        Assert.Equal("a\uFFFDb\uFFFDc\uFFFDd", SessionLog.Printable("a\u202Ab\u2066c\u2069d"));
        Assert.Equal("a\uFFFDb", SessionLog.Printable("a\rb"));
        // Its own line breaks and tabs, and every letter, stay as they are.
        Assert.Equal("one\ntwo\tthree \u00E9 \u05D0 \u2065",
                     SessionLog.Printable("one\r\ntwo\tthree \u00E9 \u05D0 \u2065"));
        var log = new SessionLog();
        log.Add("Opening: x\u202Egnp.ch10");
        Assert.Equal("Opening: x\uFFFDgnp.ch10", log.Entries[^1].Text);
    }
}

/// <summary>Runs only in the child process of
/// <see cref="SurroundingsTests.ADllInTheCurrentDirectoryOrOnPathIsNotLoaded"/>, which names the folder it plants
/// <see cref="Planted"/>.</summary>
public sealed class DllSearchProbe
{
    public const string Planted = "tmdqplant.dll", FolderVariable = "TMDQ_DLL_PROBE_FOLDER";

    private const uint AlteredSearchPath = 0x0008;

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LoadLibraryExW(string name, IntPtr file, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetErrorMode(uint mode);

    [Fact(Explicit = true)]
    public void Probe()
    {
        _ = SetErrorMode(1);   // no message box for the import that is not found
        string folder = Environment.GetEnvironmentVariable(FolderVariable)!;
        string importer = MakeImporter(folder);
        string home = Environment.CurrentDirectory, path = Environment.GetEnvironmentVariable("PATH")!;
        // Before: Windows finds it in both places, by both loads, so the rest of this test can fail.
        Assert.Equal("name, import, name, import", Found());
        Assert.True(DllSearch.Narrow());
        Assert.Equal("", Found());
        // System32's are still found by name.
        IntPtr system = LoadLibraryExW("winmm.dll", IntPtr.Zero, 0);
        Assert.True(system != IntPtr.Zero);
        Assert.True(FreeLibrary(system));

        // Which loads find the planted DLL: with its folder the current one, then with it on PATH.
        string Found()
        {
            var found = new List<string>();
            Environment.CurrentDirectory = folder;   // here, not by the parent: the test runner sets its own
            Try();
            Environment.CurrentDirectory = home;
            Environment.SetEnvironmentVariable("PATH", folder + ";" + path);
            Try();
            Environment.SetEnvironmentVariable("PATH", path);
            return string.Join(", ", found);

            void Try()
            {
                if (Loads(Planted, 0)) found.Add("name");
                if (Loads(importer, AlteredSearchPath)) found.Add("import");
            }
        }
    }

    private static bool Loads(string name, uint flags)
    {
        IntPtr module = LoadLibraryExW(name, IntPtr.Zero, flags);
        return module != IntPtr.Zero && FreeLibrary(module);
    }

    /// <summary>The core in a folder of its own, one of its imports renamed to <see cref="Planted"/>, which is not
    /// beside it: loaded by its full path as the runtime loads the core, its import is looked for.</summary>
    private static string MakeImporter(string folder)
    {
        byte[] core = File.ReadAllBytes(NativeCore.DllPath());
        string runtime = core.AsSpan().IndexOf("VCRUNTIME140.dll\0"u8) >= 0 ? "VCRUNTIME140.dll" : "VCRUNTIME140D.dll";
        int at = core.AsSpan().IndexOf(Encoding.ASCII.GetBytes(runtime + "\0"));
        Assert.True(at >= 0, "the core does not import the C runtime by the name this test renames");
        File.Copy(Path.Combine(Environment.SystemDirectory, runtime), Path.Combine(folder, Planted));
        core.AsSpan(at, runtime.Length).Clear();
        Encoding.ASCII.GetBytes(Planted).CopyTo(core, at);
        string importer = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "app")).FullName, "importer.dll");
        File.WriteAllBytes(importer, core);
        return importer;
    }
}
