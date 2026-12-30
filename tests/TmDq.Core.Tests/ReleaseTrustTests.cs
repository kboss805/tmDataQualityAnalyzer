using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// What the release rests on besides the lock files and the recorded hashes: who signed each program file in the
/// package (eng\check_package_signatures.ps1), the mitigations our binaries are built with (eng\check_hardening.ps1),
/// the WiX that writes the MSI (eng\check_wix.ps1), the one package source, and the weekly question about advisories
/// (eng\check_vulnerable_packages.ps1). Each runs the real script on files made here, then reads that the scripts that
/// must call it do, and stop when it fails.
/// </summary>
public sealed class ReleaseTrustTests : IDisposable
{
    private const string Microsoft = "Microsoft Corporation";
    private readonly string _folder = Directory.CreateDirectory(TempFiles.NewPath("trust")).FullName;

    public void Dispose() => TempFiles.TryDeleteDirectory(_folder);

    private static string Script(params string[] path) =>
        File.ReadAllText(RepoPaths.File(Path.Combine(path))).Replace("\r\n", "\n");

    /// <summary>A program file Microsoft signed that every machine running these tests has: the .NET runtime.</summary>
    private static string SignedByMicrosoft => typeof(object).Assembly.Location;

    /// <summary>A program file nobody signed: this test assembly.</summary>
    private static string Unsigned => typeof(ReleaseTrustTests).Assembly.Location;

    private static (int Exit, string Output) Signatures(params string[] arguments) =>
        Scripts.Run("check_package_signatures.ps1", 120_000, arguments);

    /// <summary>An application folder with our two files, unsigned, as it is before signing.</summary>
    private string AppFolder(string name = "app")
    {
        string app = Directory.CreateDirectory(Path.Combine(_folder, name)).FullName;
        File.Copy(Unsigned, Path.Combine(app, "tmDataQualityAnalyzer.exe"));
        File.Copy(Unsigned, Path.Combine(app, "tmdq_core.dll"));
        return app;
    }

    [Fact]
    public void AFileSignedByAPublisherThePackageShipsFromPassesAndOursWaitForTheCertificate()
    {
        string app = AppFolder();
        File.Copy(SignedByMicrosoft, Path.Combine(app, "vendor.dll"));
        File.WriteAllText(Path.Combine(app, "LICENSE.txt"), "not a program");
        (int exit, string output) = Signatures("-AppDir", app);
        Assert.True(exit == 0, "expected a pass:\n" + output);
        Assert.Contains("vendor.dll is signed by " + Microsoft, output);
        Assert.Contains("ours, not checked: tmdq_core.dll", output);
        Assert.DoesNotContain("LICENSE", output);

        // With the certificate named, the same two unsigned files are the failure.
        (exit, output) = Signatures("-AppDir", app, "-Sha1", new string('A', 40));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("tmDataQualityAnalyzer.exe: not validly signed", output);
        Assert.Contains("tmdq_core.dll: not validly signed", output);
        Assert.DoesNotContain("vendor.dll:", output);
    }

    [Fact]
    public void AValidSignatureOfAnyoneElseIsRefused()
    {
        string app = AppFolder();
        File.Copy(SignedByMicrosoft, Path.Combine(app, "vendor.dll"));
        (int exit, string output) = Signatures("-AppDir", app, "-Publishers", "Somebody Else");
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains($"vendor.dll: signed by '{Microsoft}'", output);
    }

    [Fact]
    public void OurOwnNameOnAFileSignedWithAnotherCertificateIsRefused()
    {
        string app = AppFolder();
        File.Copy(SignedByMicrosoft, Path.Combine(app, "tmdq_core.dll"), overwrite: true);
        (int exit, string output) = Signatures("-AppDir", app, "-Sha1", new string('A', 40));
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains($"tmdq_core.dll: signed by {Microsoft}, not with certificate", output);
    }

    [Theory]
    [InlineData("vendor.dll")]
    [InlineData("plugins", "vendor.dll")]        // the old check looked at the top folder only
    [InlineData("vendor.node")]                  // and at two extensions
    [InlineData("plugins", "tmdq_core.dll")]     // our name is ours at the top only
    public void AnUnsignedProgramFileIsFoundWhereverItIsAndWhateverItIsCalled(params string[] path)
    {
        string app = AppFolder();
        string file = Path.Combine(app, Path.Combine(path));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Copy(Unsigned, file);
        (int exit, string output) = Signatures("-AppDir", app);
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains(Path.Combine(path) + ": not ours, and not validly signed", output);
    }

    [Fact]
    public void AReleaseNeedsItsMsiAndItsZipAndBothSigned()
    {
        string release = Directory.CreateDirectory(Path.Combine(_folder, "release")).FullName;
        string certificate = new('A', 40);
        (int exit, string output) = Signatures("-ReleaseDir", release, "-Sha1", certificate);
        Assert.True(exit == 1, "an empty release must not read as clean:\n" + output);
        Assert.Contains("the release has no MSI", output);
        Assert.Contains("the release has no portable ZIP", output);

        // What `build_package.ps1 -SignCertSha1 ''` leaves: every file there under its release name, none signed.
        AppFolder(Path.Combine("zip", "app_portable"));
        System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(_folder, "zip"),
                                                          Path.Combine(release, "app_portable.zip"));
        File.Copy(Unsigned, Path.Combine(release, "app_setup.msi"));
        (exit, output) = Signatures("-ReleaseDir", release, "-Sha1", certificate);
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("app_setup.msi: not validly signed", output);
        Assert.Contains("tmDataQualityAnalyzer.exe: not validly signed", output);
        Assert.DoesNotContain("cannot verify", output);
    }

    [Fact]
    public void AFolderWithoutOurFilesAndABadInvocationAreNotAPass()
    {
        string empty = Directory.CreateDirectory(Path.Combine(_folder, "empty")).FullName;
        (int exit, string output) = Signatures("-AppDir", empty);
        Assert.True(exit == 1, "nothing to check must not read as clean:\n" + output);
        Assert.Contains("cannot verify", output);
        Assert.Equal(2, Signatures().Exit);
        Assert.Equal(2, Signatures("-AppDir", empty, "-ReleaseDir", empty, "-Sha1", "A").Exit);
        Assert.Equal(2, Signatures("-ReleaseDir", empty).Exit);
        Assert.Equal(2, Signatures("-AppDir", Path.Combine(_folder, "no such folder")).Exit);
    }

    [Fact]
    public void ThePackageIsCheckedBeforeSigningAndAfterAndARecordedReleaseToo()
    {
        string package = Script("deploy", "build_package.ps1");
        int signing = package.IndexOf("[5/8] Signing", StringComparison.Ordinal);
        int before = package.IndexOf("-File $checkSignatures -AppDir $AppDir\nif ($LASTEXITCODE -ne 0) {\n    throw",
                                     StringComparison.Ordinal);
        int first = package.IndexOf("Invoke-Signtool ", StringComparison.Ordinal);
        int after = package.IndexOf("-File $checkSignatures -AppDir $AppDir -Sha1 $SignCertSha1\n" +
                                    "    if ($LASTEXITCODE -ne 0) { $Failures.Add(", StringComparison.Ordinal);
        Assert.InRange(before, signing, first);
        Assert.InRange(after, first, package.IndexOf("[7/8]", StringComparison.Ordinal));

        string record = Script("eng", "check_release_hashes.ps1");
        int check = record.IndexOf("-ReleaseDir $folder -Sha1 (Get-ProjectCertSha1)", StringComparison.Ordinal);
        Assert.InRange(check, record.IndexOf("if ($Record) {", StringComparison.Ordinal),
                       record.IndexOf("[IO.File]::WriteAllLines($List", StringComparison.Ordinal));
        Assert.Contains("if ($LASTEXITCODE -ne 0) { $problems += ", record[check..]);
    }

    private static (int Exit, string Output) Hardening(params string[] arguments) =>
        Scripts.Run("check_hardening.ps1", 120_000, arguments);

    /// <summary>
    /// The Release core as built, then a copy with one mitigation's bit cleared at a time, so each is seen to be
    /// looked for. The offsets are the PE format's.
    /// </summary>
    [Fact]
    public void TheReleaseCoreHasEveryMitigationAndEachOneMissingIsNamed()
    {
        string core = Path.Combine(RepoPaths.Root, "out", "Release", "tmdq_core.dll");
        Assert.SkipUnless(File.Exists(core), @"out\Release\tmdq_core.dll has not been built here");
        (int exit, string output) = Hardening("-File", core, "-EhContinuation");
        Assert.True(exit == 0, "expected a pass:\n" + output);

        byte[] good = File.ReadAllBytes(core);
        int optional = BitConverter.ToInt32(good, 0x3C) + 24;
        int FileOffset(int rva)
        {
            int table = optional + BitConverter.ToUInt16(good, optional - 4);
            for (int s = table; ; s += 40)
            {
                int start = BitConverter.ToInt32(good, s + 12);
                if (rva >= start && rva < start + BitConverter.ToInt32(good, s + 16))
                    return rva - start + BitConverter.ToInt32(good, s + 20);
            }
        }
        int guard = FileOffset(BitConverter.ToInt32(good, optional + 112 + 80)) + 144;
        int entry = FileOffset(BitConverter.ToInt32(good, optional + 112 + 48));
        while (BitConverter.ToInt32(good, entry + 12) != 20) entry += 28;
        int cet = BitConverter.ToInt32(good, entry + 24);

        string copy = Path.Combine(_folder, "core.dll");
        foreach ((int at, byte bit, string name) in new[]
                 {
                     (optional + 70, (byte)0x40, "ASLR (/DYNAMICBASE)"),
                     (optional + 70, (byte)0x20, "64-bit ASLR"),
                     (optional + 71, (byte)0x01, "DEP"),
                     (optional + 71, (byte)0x40, "Control Flow Guard"),    // the header's flag
                     (guard + 1, (byte)0x01, "Control Flow Guard"),        // the code not instrumented
                     (guard + 1, (byte)0x04, "Control Flow Guard"),        // no table of targets
                     (guard + 2, (byte)0x40, "the exception continuation table"),
                     (cet, (byte)0x01, "CET shadow stacks"),
                 })
        {
            byte[] bad = (byte[])good.Clone();
            Assert.NotEqual(0, bad[at] & bit);
            bad[at] &= (byte)~bit;
            File.WriteAllBytes(copy, bad);
            (exit, output) = Hardening("-File", copy, "-EhContinuation");
            Assert.True(exit == 1, $"expected a refusal without {name}:\n{output}");
            Assert.Contains("built without " + name, output);
            // The one mitigation only our C++ has is asked for by name.
            if (name.StartsWith("the exception", StringComparison.Ordinal))
                Assert.Equal(0, Hardening("-File", copy).Exit);
        }
    }

    [Fact]
    public void AFileWhoseMitigationsCannotBeReadIsNotAPass()
    {
        string text = Path.Combine(_folder, "text.dll");
        File.WriteAllText(text, new string('x', 4096));
        Assert.Equal(1, Hardening("-File", text).Exit);
        Assert.Equal(1, Hardening("-File", Path.Combine(_folder, "missing.dll")).Exit);
        Assert.Equal(2, Hardening().Exit);
    }

    [Fact]
    public void TheCoresBuildAndThePackageScriptHoldBothBinariesToTheirMitigations()
    {
        Assert.Matches(@"check_hardening\.ps1'\) `\n        -File \$dll -EhContinuation\n" +
                       @"    if \(\$LASTEXITCODE -ne 0\) \{ throw ",
                       Script("eng", "build_core_dll.ps1"));
        string package = Script("deploy", "build_package.ps1");
        Match exe = Regex.Match(package, @"check_hardening\.ps1'\) `\n    -File \(Join-Path \$Publish " +
                                         @"'tmDataQualityAnalyzer\.exe'\)\nif \(\$LASTEXITCODE -ne 0\) \{ throw ");
        Assert.True(exe.Success, "the package script does not check the published exe's mitigations");
        Assert.InRange(exe.Index, 0, package.IndexOf("[4/8] Staging", StringComparison.Ordinal));
    }

    [Fact]
    public void AnotherWixThanThePinnedOneIsRefusedBeforeItRuns()
    {
        (int Exit, string Output) Wix(params string[] arguments) => Scripts.Run("check_wix.ps1", 120_000, arguments);
        string version = Regex.Match(Script("dotnet-tools.json"), "\"version\": \"([0-9.]+)\"").Groups[1].Value;
        string script = Script("eng", "check_wix.ps1");
        string pinned = Regex.Match(script, @"\$ToolContentHash = '([A-Za-z0-9+/]{86}==)'").Groups[1].Value;
        Assert.NotEmpty(pinned);

        string tool = Directory.CreateDirectory(Path.Combine(_folder, "wix")).FullName;
        string metadata = Path.Combine(tool, ".nupkg.metadata");
        File.WriteAllText(metadata, "{ \"version\": 2, \"contentHash\": \"" + pinned + "\" }");
        // The version dotnet-tools.json pins is the one with hashes: moving one without the other fails here.
        (int exit, string output) = Wix("-Version", version, "-ToolPackage", tool);
        Assert.True(exit == 0, "expected a pass:\n" + output);
        Assert.Equal(1, Wix("-Version", "9.9.9", "-ToolPackage", tool).Exit);
        File.WriteAllText(metadata, "{ \"version\": 2, \"contentHash\": \"" + pinned.ToLowerInvariant() + "\" }");
        Assert.Equal(1, Wix("-Version", version, "-ToolPackage", tool).Exit);
        File.Delete(metadata);
        Assert.Equal(1, Wix("-Version", version, "-ToolPackage", tool).Exit);

        string extension = Directory.CreateDirectory(Path.Combine(_folder, "extension")).FullName;
        (exit, output) = Wix("-Version", version, "-Extension", extension);
        Assert.True(exit == 1, "an empty folder must not read as clean:\n" + output);
        Assert.Contains("0 DLLs in", output);
        File.WriteAllText(Path.Combine(extension, "WixToolset.UI.wixext.dll"), "another one");
        (exit, output) = Wix("-Version", version, "-Extension", extension);
        Assert.True(exit == 1, "expected a refusal:\n" + output);
        Assert.Contains("WixToolset.UI.wixext.dll hashes to", output);
        Assert.Equal(2, Wix("-Version", version).Exit);

        // Each is asked for before it is used, and a refusal stops the build.
        string msi = Script("deploy", "build_msi.ps1");
        int toolCheck = msi.IndexOf("-ToolPackage (Join-Path $packages", StringComparison.Ordinal);
        int extensionCheck = msi.IndexOf("-Extension (Join-Path $Root", StringComparison.Ordinal);
        Assert.InRange(toolCheck, 0, msi.IndexOf("dotnet tool run wix", StringComparison.Ordinal));
        Assert.InRange(extensionCheck, toolCheck, msi.IndexOf("tool run wix build", StringComparison.Ordinal));
        Assert.Equal(2, Regex.Count(msi, @"-(?:ToolPackage|Extension) \([^\n]*\)\n    if \(\$LASTEXITCODE -ne 0\) " +
                                         @"\{ throw "));
        Assert.Contains("-ext \"WixToolset.UI.wixext/$WixVersion\"", msi);
    }

    [Fact]
    public void PackagesComeFromNugetOrgAndNowhereElse()
    {
        string config = Script("nuget.config");
        Assert.Matches(@"<packageSources>\s*<clear />\s*<add key=""nuget\.org"" " +
                       @"value=""https://api\.nuget\.org/v3/index\.json"" protocolVersion=""3"" />\s*</packageSources>",
                       config);
        Assert.Matches(@"<packageSourceMapping>\s*<clear />\s*<packageSource key=""nuget\.org"">\s*" +
                       @"<package pattern=""\*"" />\s*</packageSource>\s*</packageSourceMapping>", config);
    }

    private (int Exit, string Output) Advisories(string answer)
    {
        string file = Path.Combine(_folder, "answer.json");
        File.WriteAllText(file, answer);
        return Scripts.Run("check_vulnerable_packages.ps1", 120_000, "-Report", file);
    }

    [Theory]
    [InlineData("topLevelPackages")]
    [InlineData("transitivePackages")]
    public void APackageWithAnAdvisoryIsNamedWithIt(string section)
    {
        (int exit, string output) = Advisories(
            "{\"version\":1,\"projects\":[{\"path\":\"C:/x/Clean.csproj\"},{\"path\":\"C:/x/App.csproj\"," +
            "\"frameworks\":[{\"framework\":\"net10.0\",\"" + section + "\":[{\"id\":\"SkiaSharp\"," +
            "\"resolvedVersion\":\"3.0.0\",\"vulnerabilities\":[{\"severity\":\"High\"," +
            "\"advisoryurl\":\"https://github.com/advisories/GHSA-x\"}]}]}]}]}");
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("App: SkiaSharp 3.0.0: High https://github.com/advisories/GHSA-x", output);
    }

    [Fact]
    public void OnlyAnAnswerThatNamesAProjectAndNoProblemIsAPass()
    {
        (int exit, string output) = Advisories("{\"version\":1,\"projects\":[{\"path\":\"C:/x/App.csproj\"}]}");
        Assert.True(exit == 0, "expected a pass:\n" + output);
        Assert.Contains("the 1 projects", output);
        foreach (string answer in new[]
                 {
                     "", "not json", "{\"version\":1,\"projects\":[]}",
                     "{\"version\":1,\"problems\":[{\"level\":\"error\",\"text\":\"no source\"}]," +
                     "\"projects\":[{\"path\":\"C:/x/App.csproj\"}]}",
                 })
        {
            (exit, output) = Advisories(answer);
            Assert.True(exit == 1, $"'{answer}' must not read as clean:\n{output}");
            Assert.Contains(answer.Contains("no source", StringComparison.Ordinal)
                                ? "answer.json: no source" : "dotnet's answer names no project", output);
        }
    }

    [Fact]
    public void TheAdvisoriesAreAskedAboutEveryWeekWithATokenThatOnlyReads()
    {
        string workflow = Script(".github", "workflows", "package-advisories.yml");
        Assert.Matches(@"schedule:\s*\n\s*- cron: '\d+ \d+ \* \* \d'", workflow);
        Assert.Matches(@"eng\\check_vulnerable_packages\.ps1\n\s*if \(\$LASTEXITCODE -ne 0\) \{ throw ", workflow);
        Assert.Matches(@"(?m)^permissions:\n  contents: read\n\n", workflow);
        Assert.DoesNotContain(": write", workflow);
    }

    /// <summary>
    /// The package script and the Sandbox test each run the application on the PRN sample and compare with a line typed
    /// into them, and nothing but a release runs either: v4.0.0's number stayed there when the core's changed.
    /// </summary>
    [Fact]
    public void TheReleasesSmokeRunsExpectTheAnswerTheApplicationGives()
    {
        string tests = Script("tests", "TmDq.App.Tests", "Files", "OpenToChartTests.cs");
        string answer = Regex.Match(tests, @"""(ok samples=\d+ mean=[\d.]+ channel=\d+ )\|").Groups[1].Value;
        Assert.NotEmpty(answer);
        foreach (string script in new[] { "build_package.ps1", Path.Combine("sandbox", "verify_install.ps1") })
        {
            string[] typed = Regex.Matches(Script("deploy", script), @"'(ok samples=[^']*)'")
                                  .Select(m => m.Groups[1].Value).ToArray();
            Assert.Equal(new[] { answer }, typed);
        }
    }
}
