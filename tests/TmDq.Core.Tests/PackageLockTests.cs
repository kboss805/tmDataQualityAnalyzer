using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// The NuGet lock files: every package a project restores is pinned by version and by the hash of its contents
/// (packages.lock.json, committed), CI restores in locked mode, and the release publish, which cannot, is checked
/// afterwards by eng\check_publish_lock.ps1. The cases run that script on lock files written here, each one a way the
/// publish could carry a package the repository does not name, or a way the check could pass having compared
/// nothing; the rest read the repository's own files, so the pieces stay wired together.
/// </summary>
public sealed class PackageLockTests : IDisposable
{
    private static readonly string HashA = new string('A', 86) + "==";
    private static readonly string HashB = new string('B', 86) + "==";

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tmdq-lock-" + Guid.NewGuid().ToString("N")))
            .FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Package(string name, string version, string hash, string type = "Transitive") =>
        $"\"{name}\":{{\"type\":\"{type}\",\"resolved\":\"{version}\",\"contentHash\":\"{hash}\"}}";

    private static string Lock(string framework, string runtime) =>
        "{\"version\":2,\"dependencies\":{\"net10.0\":{" + framework + "},\"net10.0/win-x64\":{" + runtime + "}}}";

    private const string ProjectReference = "\"tmdq.core\":{\"type\":\"Project\"}";
    private static readonly string Ui = Package("Ui", "1.2.0", HashA, "Direct");
    private static readonly string Native = Package("Ui.Native", "3.0.1", HashB);
    private static readonly string Analyzer = Package("Microsoft.NET.ILLink.Tasks", "10.0.14", HashB, "Direct");

    /// <summary>A repository with one project and its committed lock file, and what a publish of it restored.</summary>
    private (int Exit, string Output) Check(string committed, string? published)
    {
        string project = Directory.CreateDirectory(Path.Combine(_root, "src", "App")).FullName;
        File.WriteAllText(Path.Combine(project, "App.csproj"), "<Project />");
        string committedFile = Path.Combine(project, "packages.lock.json");
        if (committed.Length > 0) File.WriteAllText(committedFile, committed);
        else File.Delete(committedFile);
        string lockDir = Directory.CreateDirectory(Path.Combine(_root, "publish-lock")).FullName;
        if (published is not null) File.WriteAllText(Path.Combine(lockDir, "App.lock.json"), published);
        return Scripts.Run("check_publish_lock.ps1", 120_000, "-PublishLockDir", lockDir, "-Root", _root);
    }

    [Fact]
    public void APublishOfTheCommittedPackagesPassesAndTheSdksOwnAnalyzerIsNamedNotCompared()
    {
        (int exit, string output) = Check(
            Lock(Ui + "," + ProjectReference, Native), Lock(Ui + "," + Analyzer + "," + ProjectReference, Native));
        Assert.True(exit == 0, "expected a pass:\n" + output);
        Assert.Contains("PASS: 2 restored packages", output);
        Assert.Contains("not compared: Microsoft.NET.ILLink.Tasks 10.0.14", output);
    }

    [Fact]
    public void APackageWhoseContentsChangedUnderTheSameVersionIsRefused()
    {
        (int exit, string output) = Check(Lock(Ui, Native), Lock(Package("Ui", "1.2.0", HashB, "Direct"), Native));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("App [net10.0] Ui 1.2.0: its contents are not what the committed lock file records", output);
        Assert.DoesNotContain("Ui.Native", output);
    }

    [Fact]
    public void AnotherVersionAndAPackageTheLockFileDoesNotNameAreRefused()
    {
        (int exit, string output) = Check(Lock(Ui, Native), Lock(Ui, Package("Ui.Native", "3.0.2", HashB)));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("App [net10.0/win-x64] Ui.Native 3.0.2: the committed lock file has 3.0.1", output);

        (exit, output) = Check(Lock(Ui, Native), Lock(Ui + "," + Package("Extra", "1.0.0", HashA), Native));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("Extra 1.0.0: not in the committed lock file", output);
    }

    [Fact]
    public void APackageInTheWrongSectionIsNotFoundInAnother()
    {
        // The native package is pinned for win-x64; the same name restored for the framework alone is another graph.
        (int exit, string output) = Check(Lock(Ui, Native), Lock(Ui + "," + Native, ""));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("App [net10.0] Ui.Native 3.0.1: not in the committed lock file", output);
    }

    [Fact]
    public void OnlyTheSdksOwnPackageIsExcusedAndAPackageWithoutAHashIsNot()
    {
        (int exit, string output) = Check(
            Lock(Ui, Native), Lock(Ui + "," + Package("Microsoft.NET.Something.Else", "10.0.14", HashA), Native));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("Microsoft.NET.Something.Else", output);

        string noHash = "\"Ui\":{\"type\":\"Direct\",\"resolved\":\"1.2.0\"}";
        (exit, output) = Check(Lock(noHash, Native), Lock(noHash, Native));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
    }

    [Fact]
    public void NothingToCompareIsNotAPass()
    {
        (int exit, string output) = Check(Lock(Ui, Native), published: null);
        Assert.True(exit == 1, "no publish lock file must not read as clean:\n" + output);
        Assert.Contains("cannot verify: no lock file in", output);

        (exit, output) = Check(Lock(Ui, Native), Lock(Analyzer + "," + ProjectReference, ""));
        Assert.True(exit == 1, "a publish that restored nothing to compare must not read as clean:\n" + output);
        Assert.Contains("cannot verify", output);

        (exit, output) = Check("", Lock(Ui, Native));
        Assert.True(exit == 1, "a project without a committed lock file must not read as clean:\n" + output);
        Assert.Contains("no committed packages.lock.json", output);

        File.Move(Path.Combine(_root, "publish-lock", "App.lock.json"),
                  Path.Combine(_root, "publish-lock", "Unknown.lock.json"));
        (int exitUnknown, string outputUnknown) = Scripts.Run("check_publish_lock.ps1", 120_000,
            "-PublishLockDir", Path.Combine(_root, "publish-lock"), "-Root", _root);
        Assert.True(exitUnknown == 1, "a lock file of no known project must not read as clean:\n" + outputUnknown);

        Assert.Equal(2, Scripts.Run("check_publish_lock.ps1", 120_000).Exit);
    }

    [Fact]
    public void EveryProjectHasACommittedLockFileThatPinsEachPackageByHashForWindowsToo()
    {
        string[] projects = new[] { "src", "tests" }
            .SelectMany(folder => Directory.GetFiles(Path.Combine(RepoPaths.Root, folder), "*.csproj",
                                                     SearchOption.AllDirectories))
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .ToArray();
        Assert.True(projects.Length >= 4, $"only {projects.Length} projects were found");
        int packages = 0;
        foreach (string project in projects)
        {
            string lockFile = Path.Combine(Path.GetDirectoryName(project)!, "packages.lock.json");
            Assert.True(File.Exists(lockFile), "no packages.lock.json beside " + Path.GetFileName(project));
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(lockFile));
            JsonElement sections = document.RootElement.GetProperty("dependencies");
            // The published application carries the win-x64 native assets: they are pinned as the rest is.
            Assert.Equal(new[] { "net10.0", "net10.0/win-x64" },
                         sections.EnumerateObject().Select(s => s.Name).ToArray());
            foreach (JsonProperty package in sections.EnumerateObject().SelectMany(s => s.Value.EnumerateObject()))
            {
                if (package.Value.GetProperty("type").GetString() == "Project") continue;
                packages++;
                Assert.Matches(@"^[A-Za-z0-9+/]{86}==$", package.Value.GetProperty("contentHash").GetString());
                // A package the SDK adds at its own version would break locked mode on the next SDK update.
                Assert.NotEqual("Microsoft.NET.ILLink.Tasks", package.Name);
            }
        }
        Assert.True(packages >= 100, $"only {packages} packages are pinned");
    }

    [Fact]
    public void LockFilesAreOnForEveryProjectCiRestoresLockedAndThePublishIsCheckedBeforeAnythingIsStaged()
    {
        string props = File.ReadAllText(RepoPaths.File("Directory.Build.props"));
        Assert.Contains("<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>", props);
        Assert.Contains("<RuntimeIdentifiers>win-x64</RuntimeIdentifiers>", props);
        Assert.Matches(@"<RestoreLockedMode Condition=""'\$\(CI\)' == 'true' and '\$\(TmDqPublishLockDir\)' == ''"">"
                       + "true</RestoreLockedMode>", props);
        // No step of the workflow may switch the runner's CI variable off, or restore with another lock file.
        string workflow = File.ReadAllText(RepoPaths.File(Path.Combine(".github", "workflows", "ci.yml")));
        Assert.DoesNotMatch(@"(?m)^\s*CI\s*:", workflow);
        Assert.DoesNotContain("RestoreLockedMode", workflow);
        Assert.DoesNotContain("TmDqPublishLockDir", workflow);

        string package = File.ReadAllText(RepoPaths.File(Path.Combine("deploy", "build_package.ps1")));
        int publish = package.IndexOf("& dotnet publish ", StringComparison.Ordinal);
        int lockDir = package.IndexOf("\"-p:TmDqPublishLockDir=$PublishLock\"", StringComparison.Ordinal);
        int check = package.IndexOf(@"eng\check_publish_lock.ps1') -PublishLockDir $PublishLock",
                                    StringComparison.Ordinal);
        int manifest = package.IndexOf("[3/8] Checking", StringComparison.Ordinal);
        Assert.True(publish > 0 && lockDir > publish, "the publish does not write its lock files aside");
        Assert.InRange(check, lockDir, manifest);
        // A failed check must stop the packaging, not print and carry on.
        Assert.Matches(@"check_publish_lock\.ps1[^\r\n]*\r?\n\s*if \(\$LASTEXITCODE -ne 0\) \{ throw ", package);
    }
}
