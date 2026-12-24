using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// The two native projects' source lists against the files on disk. MSBuild compiles only what a project lists, so a
/// core source left out of tmdq_core.vcxproj is a link error at best, and a test file left out of
/// tmdq_core_tests.vcxproj is a suite that silently never runs. Since the v2.x application went (plan step 6.1), every
/// source in src/core/src is a core source, and these checks are the only ones that hold the projects to the disk. The
/// core's, the ABI's and irig106's sources are listed once, in src/core/tmdq_native.props, which both projects import.
/// </summary>
public class NativeProjectTests
{
    private static string CoreFolder => Path.Combine(Env.RepoRoot, "src", "core");

    private static string Sources => Path.Combine(CoreFolder, "src");

    private static string Abi => Path.Combine(CoreFolder, "abi");

    private static string TestsFolder => Path.Combine(Env.RepoRoot, "tests", "core");

    /// <summary>The DQE test-data generator (version 4.0, phase 1): a tool of its own whose sources but main.cpp the
    /// native tests compile too.</summary>
    private static string DqeGenFolder => Path.Combine(Env.RepoRoot, "tests", "tools", "dqegen");

    /// <summary>The full paths a project compiles, from its <c>ClCompile</c> items and those of the files it imports
    /// from this repository (tmdq_native.props: Visual Studio's own, <c>$(VCTargetsPath)</c>, are not followed). An
    /// import's relative path is its file's folder's; an item's is the project's, wherever the item is written, and
    /// <c>$(MSBuildThisFileDirectory)</c> is the folder of the file that writes it, as MSBuild reads them.</summary>
    private static string[] Compiled(string project, string? file = null)
    {
        file ??= project;
        XDocument doc = XDocument.Load(file);
        string projectFolder = Path.GetDirectoryName(project)!;
        string thisFolder = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
        string Resolve(string path) =>
            Path.GetFullPath(Path.Combine(projectFolder,
                                          path.Replace("$(MSBuildThisFileDirectory)", thisFolder,
                                                       StringComparison.Ordinal)));
        var imported = doc.Descendants().Where(e => e.Name.LocalName == "Import")
                          .Select(e => e.Attribute("Project")!.Value)
                          .Where(p => !p.StartsWith("$(VCTargetsPath)", StringComparison.Ordinal))
                          .SelectMany(p => Compiled(project, Path.GetFullPath(Path.Combine(thisFolder, p))));
        return doc.Descendants().Where(e => e.Name.LocalName == "ClCompile" && e.Attribute("Include") is not null)
                  .Select(e => Resolve(e.Attribute("Include")!.Value))
                  .Concat(imported).ToArray();
    }

    private static string[] Under(string folder, string[] compiled) =>
        compiled.Where(p => string.Equals(Path.GetDirectoryName(p), Path.GetFullPath(folder),
                                          StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.GetFileName(p).ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The files a folder holds, never none: an empty answer would make every comparison with a project's
    /// list pass whatever the list says, which is what a path to the wrong folder gives.</summary>
    private static string[] OnDisk(string folder, string pattern)
    {
        string[] files = Directory.GetFiles(folder, pattern).Select(p => Path.GetFileName(p).ToLowerInvariant())
                                  .Order(StringComparer.Ordinal).ToArray();
        Assert.True(files.Length > 0, "no " + pattern + " in " + folder);
        return files;
    }

    private static string[] Core => Compiled(Path.Combine(CoreFolder, "tmdq_core.vcxproj"));

    private static string[] Tests => Compiled(Path.Combine(TestsFolder, "tmdq_core_tests.vcxproj"));

    [Fact]
    public void EveryFileAProjectCompilesExistsAndIsListedOnce()
    {
        foreach (string[] list in new[] { Core, Tests })
        {
            Assert.NotEmpty(list);
            Assert.All(list, p => Assert.True(File.Exists(p), p + " is listed but does not exist"));
            Assert.Equal(list.Length, list.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
    }

    [Fact]
    public void TheDllCompilesEveryCoreAndAbiSource()
    {
        Assert.Equal(OnDisk(Sources, "*.cpp"), Under(Sources, Core));
        Assert.Equal(OnDisk(Abi, "*.cpp"), Under(Abi, Core));
    }

    [Fact]
    public void TheCoreHeadersAreOneFolderAndAreIncludedByTheirBareNames()
    {
        // The flattened include/ (audit S1): a subfolder would need an include directory of its own in both native
        // projects and in the generated compile_flags.txt, and a header's place in the tree would say something the
        // header's name already says.
        string include = Path.Combine(CoreFolder, "include");
        Assert.Empty(Directory.GetDirectories(include));
        Assert.NotEmpty(Directory.GetFiles(include, "*.h"));
    }

    [Fact]
    public void TheNativeTestsCompileEveryTestFileAndTheDllsOwnSources()
    {
        string tests = TestsFolder;
        Assert.Equal(OnDisk(tests, "*.cpp"), Under(tests, Tests));
        // The tests build the core and the ABI in, so they test the very sources the DLL is made of; and the DQE
        // generator's, so they can build the committed synthetic recording again. Nothing else.
        Assert.Equal(Core.Order(StringComparer.OrdinalIgnoreCase),
                     Tests.Where(p => !p.StartsWith(tests, StringComparison.OrdinalIgnoreCase)
                                      && !p.StartsWith(DqeGenFolder, StringComparison.OrdinalIgnoreCase))
                          .Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(OnDisk(DqeGenFolder, "*.cpp").Where(f => f != "main.cpp"), Under(DqeGenFolder, Tests));
    }

    [Fact]
    public void TheDqeGeneratorCompilesItsSourcesAndTheDllsOwn()
    {
        // tests/tools/dqegen/dqegen.vcxproj: every source of its folder, and the sources the DLL is made of (the packet
        // writer and the header are the core's).
        string[] compiled = Compiled(Path.Combine(DqeGenFolder, "dqegen.vcxproj"));
        Assert.Equal(OnDisk(DqeGenFolder, "*.cpp"), Under(DqeGenFolder, compiled));
        Assert.Equal(Core.Order(StringComparer.OrdinalIgnoreCase),
                     compiled.Where(p => !p.StartsWith(DqeGenFolder, StringComparison.OrdinalIgnoreCase))
                             .Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void TheFuzzTargetsTheScriptRunsAreTheOnesTheFuzzerHasEachWithSeeds()
    {
        // Three lists by hand: the table in fuzz_targets.cpp, and eng\fuzz.ps1's allowed and default targets.
        string fuzz = Path.Combine(Env.RepoRoot, "tests", "fuzz");
        string source = File.ReadAllText(Path.Combine(fuzz, "fuzz_targets.cpp"));
        string[] table = [.. Regex.Matches(source, @"^    \{""(\w+)"", ", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal)];
        Assert.NotEmpty(table);
        string script = File.ReadAllText(Path.Combine(Env.RepoRoot, "eng", "fuzz.ps1"));
        foreach (string list in new[] { @"ValidateSet\(('toml'[^)]*)\)", @"\$Target = @\(([^)]*)\)" })
        {
            string[] named = [.. Regex.Matches(Regex.Match(script, list).Groups[1].Value, @"'(\w+)'")
                .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal)];
            Assert.Equal(table, named);
        }
        Assert.Equal(table, Directory.GetDirectories(Path.Combine(fuzz, "seeds"))
            .Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheFuzzerCompilesItsTargetsAndTheDllsOwnSourcesInstrumented()
    {
        // tests/fuzz/tmdq_fuzz.vcxproj (eng\fuzz.ps1): its targets, and the sources the DLL is made of, every one
        // instrumented, because the project itself asks for TmdqSanitize=fuzzer: a fuzz build without the coverage
        // and AddressSanitizer would run and find nothing.
        string fuzz = Path.Combine(Env.RepoRoot, "tests", "fuzz");
        string project = Path.Combine(fuzz, "tmdq_fuzz.vcxproj");
        string[] compiled = Compiled(project);
        Assert.Equal(OnDisk(fuzz, "*.cpp"), Under(fuzz, compiled));
        Assert.Equal(Core.Order(StringComparer.OrdinalIgnoreCase),
                     compiled.Where(p => !p.StartsWith(fuzz, StringComparison.OrdinalIgnoreCase))
                             .Order(StringComparer.OrdinalIgnoreCase));
        Assert.Contains(XDocument.Load(project).Descendants(),
                        e => e.Name.LocalName == "TmdqSanitize" && e.Attribute("Condition") is null
                             && e.Value == "fuzzer");
    }
}
