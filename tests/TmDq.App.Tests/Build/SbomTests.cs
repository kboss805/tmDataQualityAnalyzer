using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// eng\gen_sbom.ps1, which writes the release's software bill of materials (CycloneDX 1.6) from the publish's deps
/// file, its lock file and the staged application folder. A user's scanner matches the SBOM's package URLs and
/// versions against advisories, so a component left out, or listed at the wrong version, is an advisory that never
/// reaches them. Each case writes a deps file, a packages folder and an application folder of its own and runs the
/// real script.
/// </summary>
public sealed class SbomTests : IDisposable
{
    private readonly string _dir = TempFiles.NewPath("sbom");
    private readonly Dictionary<string, object> _target = new();
    private readonly Dictionary<string, object> _libraries = new();
    private string App => Path.Combine(_dir, "app");

    public SbomTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "packages"));
        Directory.CreateDirectory(App);
    }

    public void Dispose()
    {
        TempFiles.TryDeleteDirectory(_dir);
    }

    /// <summary>A package in the packages folder, listed in the deps file with one runtime file.</summary>
    private void AddPackage(string id, string version, string licenseXml, byte[]? sha512 = null,
                            string type = "package")
    {
        string folder = Path.Combine(_dir, "packages", id.ToLowerInvariant(), version.ToLowerInvariant());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id.ToLowerInvariant() + ".nuspec"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<package><metadata>" +
            $"<id>{id}</id><version>{version}</version>{licenseXml}</metadata></package>\n");
        string key = (type == "runtimepack" ? "runtimepack." : "") + id + "/" + version;
        _target[key] = new Dictionary<string, object>
        {
            ["runtime"] = new Dictionary<string, object> { [$"lib/net10.0/{id}.dll"] = new { } },
        };
        var library = new Dictionary<string, object> { ["type"] = type };
        if (sha512 != null) library["sha512"] = "sha512-" + Convert.ToBase64String(sha512);
        _libraries[key] = library;
    }

    private static string Mit => "<license type=\"expression\">MIT</license>";

    /// <summary>The publish's lock file, holding the Native AOT runtime package at a version.</summary>
    private string WriteLock(string? ilcVersion, byte[] hash)
    {
        string dir = Path.Combine(_dir, "lock");
        Directory.CreateDirectory(dir);
        var deps = new Dictionary<string, object>();
        if (ilcVersion != null)
        {
            deps["runtime.win-x64.Microsoft.DotNet.ILCompiler"] = new Dictionary<string, object>
            {
                ["type"] = "Direct", ["resolved"] = ilcVersion, ["contentHash"] = Convert.ToBase64String(hash),
            };
        }
        File.WriteAllText(Path.Combine(dir, "TmDq.App.lock.json"), JsonSerializer.Serialize(new
        {
            version = 2,
            dependencies = new Dictionary<string, object> { ["net10.0/win-x64"] = deps },
        }));
        return dir;
    }

    private (int Exit, string Output, JsonDocument? Bom) Run(bool nativeCore = false, string? lockDir = null,
                                                            string version = "4.0.0")
    {
        // The application's own project is in every deps file and is never a third party.
        _target["tmDataQualityAnalyzer/4.0.0"] = new Dictionary<string, object>
        {
            ["runtime"] = new Dictionary<string, object> { ["tmDataQualityAnalyzer.dll"] = new { } },
        };
        _libraries["tmDataQualityAnalyzer/4.0.0"] = new Dictionary<string, object> { ["type"] = "project" };
        const string rid = ".NETCoreApp,Version=v10.0/win-x64";
        string deps = Path.Combine(_dir, "app.deps.json");
        File.WriteAllText(deps, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["runtimeTarget"] = new Dictionary<string, object> { ["name"] = rid },
            ["targets"] = new Dictionary<string, object> { [rid] = _target },
            ["libraries"] = _libraries,
        }));
        if (!Directory.EnumerateFiles(App, "*", SearchOption.AllDirectories).Any())
        {
            File.WriteAllText(Path.Combine(App, "tmDataQualityAnalyzer.exe"), "exe");
        }
        string output = Path.Combine(_dir, "out", "sbom.cdx.json");
        var args = new List<string>
        {
            "-DepsFile", deps, "-AppDir", App, "-Version", version, "-Out", output,
            "-PackagesFolder", Path.Combine(_dir, "packages"),
        };
        if (lockDir != null) { args.Add("-PublishLockDir"); args.Add(lockDir); }
        if (!nativeCore) args.Add("-NoNativeCore");
        var (exit, text) = Scripts.Run("gen_sbom.ps1", 60_000, args);
        return (exit, text, File.Exists(output) ? JsonDocument.Parse(File.ReadAllText(output)) : null);
    }

    private static List<JsonElement> Components(JsonDocument bom, string type) =>
        bom.RootElement.GetProperty("components").EnumerateArray()
           .Where(c => c.GetProperty("type").GetString() == type).ToList();

    private static JsonElement Library(JsonDocument bom, string name) =>
        Components(bom, "library").Single(c => c.GetProperty("name").GetString() == name);

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    [Fact]
    public void EachShippedPackageIsListedWithItsPackageUrlHashAndLicense()
    {
        byte[] sha = SHA512.HashData("Some.Lib"u8.ToArray());
        AddPackage("Some.Lib", "1.2.3", Mit, sha);
        AddPackage("Other.Lib", "4.5.6", "<license type=\"file\">LICENSE.txt</license>");
        var r = Run();
        Assert.True(r.Exit == 0, r.Output);
        JsonElement some = Library(r.Bom!, "Some.Lib");
        Assert.Equal("1.2.3", some.GetProperty("version").GetString());
        Assert.Equal("pkg:nuget/Some.Lib@1.2.3", some.GetProperty("purl").GetString());
        JsonElement hash = some.GetProperty("hashes")[0];
        Assert.Equal("SHA-512", hash.GetProperty("alg").GetString());
        Assert.Equal(Hex(sha), hash.GetProperty("content").GetString());
        Assert.Equal("MIT", some.GetProperty("licenses")[0].GetProperty("expression").GetString());
        Assert.Contains("LICENSE.txt",
            Library(r.Bom!, "Other.Lib").GetProperty("licenses")[0].GetProperty("license").GetProperty("name")
                                        .GetString());
        // The application's own project is the BOM's subject, not one of its components.
        Assert.DoesNotContain(Components(r.Bom!, "library"),
                              c => c.GetProperty("name").GetString()!.StartsWith("tmDataQuality",
                                                                                   StringComparison.Ordinal));
    }

    [Fact]
    public void TheRuntimePackIsListedUnderItsPackageName()
    {
        AddPackage("Microsoft.NETCore.App.Runtime.win-x64", "10.0.1", Mit, type: "runtimepack");
        var r = Run();
        Assert.True(r.Exit == 0, r.Output);
        Assert.Equal("pkg:nuget/Microsoft.NETCore.App.Runtime.win-x64@10.0.1",
                     Library(r.Bom!, "Microsoft.NETCore.App.Runtime.win-x64").GetProperty("purl").GetString());
    }

    [Fact]
    public void EveryFileInTheApplicationFolderIsListedWithItsSha256()
    {
        AddPackage("Some.Lib", "1.0.0", Mit);
        Directory.CreateDirectory(Path.Combine(App, "settings"));
        File.WriteAllText(Path.Combine(App, "tmDataQualityAnalyzer.exe"), "the exe");
        // Not "prn.toml": PRN is a device name, which Windows Server 2022 (CI) opens in place of the file.
        File.WriteAllText(Path.Combine(App, "settings", "default.toml"), "a template");
        var r = Run();
        Assert.True(r.Exit == 0, r.Output);
        var files = Components(r.Bom!, "file").ToDictionary(f => f.GetProperty("name").GetString()!,
                                                            f => f.GetProperty("hashes")[0]);
        Assert.Equal(new[] { "settings/default.toml", "tmDataQualityAnalyzer.exe" }, files.Keys.Order());
        Assert.Equal(Hex(SHA256.HashData("a template"u8.ToArray())),
                     files["settings/default.toml"].GetProperty("content").GetString());
        Assert.Equal("SHA-256", files["settings/default.toml"].GetProperty("alg").GetString());
    }

    [Fact]
    public void TheNativeAotRuntimeIsReadFromThePublishLockFile()
    {
        AddPackage("Some.Lib", "1.0.0", Mit);
        byte[] hash = SHA512.HashData("ilc"u8.ToArray());
        var r = Run(lockDir: WriteLock("10.0.16", hash));
        Assert.True(r.Exit == 0, r.Output);
        JsonElement ilc = Library(r.Bom!, "runtime.win-x64.Microsoft.DotNet.ILCompiler");
        Assert.Equal("10.0.16", ilc.GetProperty("version").GetString());
        Assert.Equal(Hex(hash), ilc.GetProperty("hashes")[0].GetProperty("content").GetString());
    }

    [Fact]
    public void ALockFileWithoutTheNativeAotRuntimeFails()
    {
        // A publish lock without it is not a Native AOT publish: the SBOM would leave out code the exe holds.
        AddPackage("Some.Lib", "1.0.0", Mit);
        var r = Run(lockDir: WriteLock(null, Array.Empty<byte>()));
        Assert.NotEqual(0, r.Exit);
        Assert.Contains("ILCompiler", r.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNativeCoresLibraryIsListedAtTheVersionItsHeaderNames()
    {
        AddPackage("Some.Lib", "1.0.0", Mit);
        var r = Run(nativeCore: true);
        Assert.True(r.Exit == 0, r.Output);
        string config = File.ReadAllText(Path.Combine(Repo.Root, "third_party", "irig106", "include", "config.h"));
        string version = Regex.Match(config, "#define\\s+VERSION\\s+\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(version);
        JsonElement irig = Library(r.Bom!, "irig106");
        Assert.Equal(version, irig.GetProperty("version").GetString());
        Assert.Equal("BSD-3-Clause",
                     irig.GetProperty("licenses")[0].GetProperty("license").GetProperty("id").GetString());
        // Which sources they are: "irig106 1.3.0" alone can be matched against no advisory.
        Assert.Matches("^pkg:github/bbaggerman/irig106lib@[0-9a-f]{40}$", irig.GetProperty("purl").GetString());
        Assert.Equal("https://github.com/bbaggerman/irig106lib",
                     irig.GetProperty("externalReferences")[0].GetProperty("url").GetString());
    }

    [Fact]
    public void TheVisualCppRuntimeBesideTheCoreIsAComponent()
    {
        AddPackage("Some.Lib", "1.0.0", Mit);
        File.WriteAllText(Path.Combine(App, "VCRUNTIME140.dll"), "not a real PE: no version");
        File.WriteAllText(Path.Combine(App, "tmdq_core.dll"), "core");
        var r = Run();
        Assert.True(r.Exit == 0, r.Output);
        Assert.Equal("Microsoft Corporation",
                     Library(r.Bom!, "VCRUNTIME140").GetProperty("supplier").GetProperty("name").GetString());
        Assert.DoesNotContain(Components(r.Bom!, "library"), c => c.GetProperty("name").GetString() == "tmdq_core");
    }

    [Fact]
    public void TheDocumentIsCycloneDxWithEveryReferenceResolved()
    {
        AddPackage("Some.Lib", "1.0.0", Mit);
        AddPackage("Other.Lib", "2.0.0", Mit);
        var r = Run(nativeCore: true, lockDir: WriteLock("10.0.16", SHA512.HashData("x"u8.ToArray())),
                    version: "4.1.2");
        Assert.True(r.Exit == 0, r.Output);
        JsonElement root = r.Bom!.RootElement;
        Assert.Equal("CycloneDX", root.GetProperty("bomFormat").GetString());
        Assert.Equal("1.6", root.GetProperty("specVersion").GetString());
        Assert.Matches("^urn:uuid:[0-9a-f-]{36}$", root.GetProperty("serialNumber").GetString()!);
        JsonElement app = root.GetProperty("metadata").GetProperty("component");
        Assert.Equal("4.1.2", app.GetProperty("version").GetString());
        Assert.Equal("GPL-3.0-only",
                     app.GetProperty("licenses")[0].GetProperty("license").GetProperty("id").GetString());

        var refs = root.GetProperty("components").EnumerateArray()
                       .Select(c => c.GetProperty("bom-ref").GetString()!).ToList();
        Assert.Equal(refs.Count, refs.Distinct(StringComparer.Ordinal).Count());
        JsonElement dependency = root.GetProperty("dependencies").EnumerateArray().Single();
        Assert.Equal(app.GetProperty("bom-ref").GetString(), dependency.GetProperty("ref").GetString());
        var dependsOn = dependency.GetProperty("dependsOn").EnumerateArray().Select(d => d.GetString()!).ToList();
        // Every library the application is made of, and nothing that is not a component.
        Assert.Equal(Components(r.Bom!, "library").Count, dependsOn.Count);
        Assert.All(dependsOn, d => Assert.Contains(d, refs));
    }

    [Fact]
    public void AVersionThatIsNotThreeNumbersFails()
    {
        AddPackage("Some.Lib", "1.0.0", Mit);
        var r = Run(version: "4.0");
        Assert.NotEqual(0, r.Exit);
        Assert.Null(r.Bom);
    }
}
