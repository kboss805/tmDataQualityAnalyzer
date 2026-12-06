using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// eng\check_package_licenses.ps1, which every .NET project here runs after restore (plan decision D5: no
/// package outside the open-source allow-list, so no Avalonia Accelerate component can arrive). Each case writes
/// a packages folder and an assets file of its own and runs the real script, as the build does.
/// </summary>
public sealed class PackageLicenseTests : IDisposable
{
    private readonly string _dir = TempFiles.NewPath("licenses");
    private readonly List<(string Id, string Version)> _packages = new();

    public PackageLicenseTests() => Directory.CreateDirectory(Path.Combine(_dir, "packages"));

    public void Dispose()
    {
        TempFiles.TryDeleteDirectory(_dir);
    }

    /// <summary>Puts a package in the packages folder with the given license metadata (the inner XML of
    /// &lt;metadata&gt; after the id and version), and optionally a file inside it.</summary>
    private void AddPackage(string id, string version, string licenseXml, (string Name, string Text)? file = null)
    {
        string folder = Path.Combine(_dir, "packages", id.ToLowerInvariant(), version.ToLowerInvariant());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id.ToLowerInvariant() + ".nuspec"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">\n" +
            $"  <metadata>\n    <id>{id}</id>\n    <version>{version}</version>\n    {licenseXml}\n" +
            "  </metadata>\n</package>\n");
        if (file is { } f) File.WriteAllText(Path.Combine(folder, f.Name), f.Text);
        _packages.Add((id, version));
    }

    private void AddListedOnly(string id, string version) => _packages.Add((id, version));

    private string WriteAssets(bool withFolder = true)
    {
        var libraries = _packages.ToDictionary(
            p => p.Id + "/" + p.Version,
            p => (object)new Dictionary<string, object>
            {
                ["type"] = "package",
                ["path"] = (p.Id + "/" + p.Version).ToLowerInvariant(),
            });
        // A project reference is listed too, and must be ignored: it is not a package.
        libraries["TmDq.Core/1.0.0"] = new Dictionary<string, object>
        {
            ["type"] = "project", ["path"] = "../TmDq.Core/TmDq.Core.csproj"
        };
        var assets = new Dictionary<string, object>
        {
            ["version"] = 3,
            ["libraries"] = libraries,
            ["packageFolders"] = withFolder
                ? new Dictionary<string, object>
                {
                    [Path.Combine(_dir, "packages") + Path.DirectorySeparatorChar] = new { }
                }
                : new Dictionary<string, object>(),
        };
        string path = Path.Combine(_dir, "project.assets.json");
        File.WriteAllText(path, JsonSerializer.Serialize(assets));
        return path;
    }

    private static (int Exit, string Output) Run(string assets)
    {
        var start = new ProcessStartInfo("powershell")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                     Repo.File(Path.Combine("eng", "check_package_licenses.ps1")),
                                     "-AssetsFile", assets })
            start.ArgumentList.Add(a);
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "the license check did not finish");
        return (process.ExitCode, output);
    }

    private static void Passes((int Exit, string Output) r, int packages)
    {
        Assert.True(r.Exit == 0, "expected a pass:\n" + r.Output);
        Assert.Contains($"{packages} package(s) checked, all on the allow-list", r.Output);
        Assert.DoesNotContain("error TMDQLIC", r.Output);
    }

    private static void Fails((int Exit, string Output) r, string package, string why)
    {
        Assert.True(r.Exit != 0, "expected a failure:\n" + r.Output);
        // In MSBuild's canonical error form, naming the package and the reason.
        Assert.Contains($"error TMDQLIC: {package}", r.Output);
        Assert.Contains(why, r.Output);
    }

    private static string Expression(string spdx) => $"<license type=\"expression\">{spdx}</license>";

    [Fact]
    public void PackagesUnderAllowedLicensesPass()
    {
        AddPackage("Avalonia", "12.1.4", Expression("MIT"));
        AddPackage("xunit.v3", "3.2.2", Expression("Apache-2.0"));
        AddPackage("Some.Bsd", "1.0.0", Expression("BSD-3-Clause"));
        AddPackage("Other.Bsd", "1.0.0", Expression("BSD-2-Clause"));
        Passes(Run(WriteAssets()), 4);
    }

    [Fact]
    public void AProprietaryPackageFailsTheCheck()
    {
        // What an Accelerate component looks like to restore: a license that is not an open-source one.
        AddPackage("Avalonia", "12.1.4", Expression("MIT"));
        AddPackage("Avalonia.Controls.TreeDataGrid.Pro", "12.0.0", Expression("LicenseRef-Avalonia-Commercial"));
        Fails(Run(WriteAssets()), "Avalonia.Controls.TreeDataGrid.Pro 12.0.0", "is not on the allow-list");
    }

    [Fact]
    public void ACopyleftLicenseOutsideTheListFails()
    {
        // Open source, but not on the list: widening the list is a decision, not a default.
        AddPackage("Some.Lib", "1.0.0", Expression("LGPL-2.1-only"));
        Fails(Run(WriteAssets()), "Some.Lib 1.0.0", "is not on the allow-list");
    }

    [Fact]
    public void AnExpressionPassesOnlyIfOneAlternativeIsWhollyAllowed()
    {
        AddPackage("Either", "1.0.0", Expression("LicenseRef-Proprietary OR MIT"));
        AddPackage("Grouped", "1.0.0", Expression("(MIT AND Apache-2.0)"));
        Passes(Run(WriteAssets()), 2);
    }

    [Fact]
    public void AnExpressionWithAnyDisallowedTermInEveryAlternativeFails()
    {
        AddPackage("Both", "1.0.0", Expression("MIT AND LicenseRef-Proprietary"));
        Fails(Run(WriteAssets()), "Both 1.0.0", "is not on the allow-list");
    }

    [Fact]
    public void AnUnreviewedLicenseFileFails()
    {
        AddPackage("Some.Natives", "1.0.0", "<license type=\"file\">LICENSE</license>",
                   ("LICENSE", "All rights reserved."));
        Fails(Run(WriteAssets()), "Some.Natives 1.0.0", "read it and add the package to $Reviewed");
    }

    [Fact]
    public void TheReviewedLicenseFilePassesOnlyWhileItIsTheOneReviewed()
    {
        // The real reviewed entry: ANGLE's BSD 3-clause text, pinned by hash. Reproduce the package with the
        // shipped file's exact bytes, then with one byte added.
        AddPackage("Avalonia.Angle.Windows.Natives", "2.1.27548.20260419", "<license type=\"file\">LICENSE</license>");
        string copy = Path.Combine(_dir, "packages", "avalonia.angle.windows.natives", "2.1.27548.20260419", "LICENSE");
        File.Copy(LicenseOfRestoredAngle(), copy);
        Assert.Equal("54AFF7276217DF9F6B5181613999D208C9E40D2B1D51BF55217837E6871A4A63",
                     Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copy))));
        Passes(Run(WriteAssets()), 1);

        File.AppendAllText(copy, " ");
        Fails(Run(WriteAssets()), "Avalonia.Angle.Windows.Natives", "is not the one reviewed");
    }

    [Fact]
    public void ALicenseFileMissingFromThePackageFails()
    {
        AddPackage("Some.Natives", "1.0.0", "<license type=\"file\">LICENSE.txt</license>");
        Fails(Run(WriteAssets()), "Some.Natives 1.0.0", "is not in the package");
    }

    [Fact]
    public void ALicenseUrlIsAcceptedOnlyFromTheNuGetLicenseService()
    {
        AddPackage("Old.Mit", "1.0.0", "<licenseUrl>https://licenses.nuget.org/MIT</licenseUrl>");
        Passes(Run(WriteAssets()), 1);
    }

    [Fact]
    public void AnyOtherLicenseUrlFails()
    {
        AddPackage("Old.Vendor", "1.0.0", "<licenseUrl>https://example.com/eula.html</licenseUrl>");
        Fails(Run(WriteAssets()), "Old.Vendor 1.0.0", "has only a license URL");
    }

    [Fact]
    public void ANuGetLicenseUrlNamingADisallowedLicenseFails()
    {
        AddPackage("Old.Gpl", "1.0.0", "<licenseUrl>https://licenses.nuget.org/GPL-2.0-only</licenseUrl>");
        Fails(Run(WriteAssets()), "Old.Gpl 1.0.0", "names a license not on the allow-list");
    }

    [Fact]
    public void ALicenseOfAnUnknownTypeFails()
    {
        AddPackage("Odd", "1.0.0", "<license type=\"other\">MIT</license>");
        Fails(Run(WriteAssets()), "Odd 1.0.0", "unknown type 'other'");
    }

    [Fact]
    public void APackageWithNoLicenseFails()
    {
        AddPackage("Bare", "1.0.0", "<description>no license at all</description>");
        Fails(Run(WriteAssets()), "Bare 1.0.0", "declares no license");
    }

    [Fact]
    public void APackageWhoseNuspecCannotBeFoundFails()
    {
        AddPackage("Avalonia", "12.1.4", Expression("MIT"));
        AddListedOnly("Ghost", "1.0.0");
        Fails(Run(WriteAssets()), "Ghost 1.0.0", "no .nuspec found");
    }

    [Fact]
    public void EveryOffenderIsNamedNotJustTheFirst()
    {
        AddPackage("First.Bad", "1.0.0", Expression("LicenseRef-A"));
        AddPackage("Fine", "1.0.0", Expression("MIT"));
        AddPackage("Second.Bad", "1.0.0", Expression("LicenseRef-B"));
        var r = Run(WriteAssets());
        Fails(r, "First.Bad 1.0.0", "is not on the allow-list");
        Fails(r, "Second.Bad 1.0.0", "is not on the allow-list");
        Assert.Contains("2 of 3 package(s)", r.Output);
    }

    [Fact]
    public void AMissingAssetsFileOrPackagesFolderFails()
    {
        var missing = Run(Path.Combine(_dir, "nowhere", "project.assets.json"));
        Assert.True(missing.Exit != 0);
        Assert.Contains("error TMDQLIC: no assets file", missing.Output);

        AddPackage("Avalonia", "12.1.4", Expression("MIT"));
        var noFolder = Run(WriteAssets(withFolder: false));
        Assert.True(noFolder.Exit != 0);
        Assert.Contains("names no packages folder", noFolder.Output);
    }

    [Fact]
    public void EveryProjectInTheSolutionGetsTheCheckAndTheVersion()
    {
        // Directory.Build.props and Directory.Build.targets at the root bring the version and the check to every
        // project. A project they miss (a condition that is never true for it, a project that opts out) is not
        // checked at all, and ships 1.0.0, and its own build cannot notice either: so ask MSBuild what each project
        // evaluates to.
        string script = Path.GetFullPath(Repo.File(Path.Combine("eng", "check_package_licenses.ps1")));
        string version = VersionTests.HeaderVersion();
        foreach (string project in new[] { "TmDq.Core", "TmDq.Core.Tests", "TmDq.App", "TmDq.App.Tests" })
        {
            var values = BuildTool.Evaluate(Repo.File(Path.Combine(Repo.Project(project), project + ".csproj")),
                                            "TmDqLicenseScript", "Version");
            Assert.True(string.Equals(script, values["TmDqLicenseScript"], StringComparison.OrdinalIgnoreCase),
                        project + " does not get the license check: TmDqLicenseScript is '"
                        + values["TmDqLicenseScript"] + "'");
            Assert.True(version == values["Version"],
                        project + " does not get the version: Version is '" + values["Version"] + "'");
        }
    }

    [Fact]
    public void TheAppsRealPackagesPass()
    {
        // The real thing: the restore output of this test project and what it references, transitive packages
        // included. Restoring this project restores those, so their assets are always there when these tests run.
        // (TmDq.Core.Tests is not in that graph; its own build runs the same check.)
        foreach (string project in new[] { "TmDq.Core", "TmDq.App", "TmDq.App.Tests" })
        {
            string assets = Path.Combine(Repo.Project(project), "obj", "project.assets.json");
            Assert.True(File.Exists(assets), project + " has not been restored: " + assets);
            var r = Run(assets);
            Assert.True(r.Exit == 0, project + ":\n" + r.Output);
        }
    }

    /// <summary>ANGLE's license as restore put it on disk for the application (Avalonia.Desktop brings it).</summary>
    private static string LicenseOfRestoredAngle()
    {
        string assets = Path.Combine(Repo.Root, "src", "TmDq.App", "obj", "project.assets.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(assets));
        foreach (JsonProperty folder in doc.RootElement.GetProperty("packageFolders").EnumerateObject())
        {
            string license = Path.Combine(folder.Name, "avalonia.angle.windows.natives", "2.1.27548.20260419",
                                          "LICENSE");
            if (File.Exists(license)) return license;
        }
        throw new FileNotFoundException(
            "the application's restore did not bring Avalonia.Angle.Windows.Natives 2.1.27548.20260419");
    }
}
