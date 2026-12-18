using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// eng\check_release_hashes.ps1, which a weekly workflow runs: the published releases against eng\release-hashes.txt
/// (each release's tag commit and the SHA-256 of each of its files). It exists to notice a release page that was
/// tampered with, so every case here is one tampering, or one way the check could pass having compared nothing. Each
/// runs the real script, GitHub's side given as a file (<c>-State</c>).
/// </summary>
public sealed class ReleaseHashesTests : IDisposable
{
    private const string CommitA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string CommitB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static readonly string Hash1 = new('1', 64);
    private static readonly string Hash2 = new('2', 64);
    private static readonly string Hash3 = new('3', 64);
    private static readonly string Other = new('f', 64);

    private readonly string _folder =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tmdq-hashes-" + Guid.NewGuid().ToString("N")))
            .FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Two releases, three files: what the list says, and what GitHub has when nothing was touched.</summary>
    private static readonly string GoodList = string.Join("\r\n",
        "# a comment", "", $"v2.0.0 {CommitB}", $"  {Hash3}  app-v2.0.0_setup.msi", "",
        $"v1.0.0 {CommitA}", $"  {Hash1}  app-v1.0.0_portable.zip", $"  {Hash2}  app-v1.0.0_setup.msi", "");

    private static string Release(string tag, string commit, params (string Name, string Hash)[] assets) =>
        $"{{\"tag\":\"{tag}\",\"commit\":\"{commit}\",\"assets\":["
        + string.Join(",", assets.Select(a => $"{{\"name\":\"{a.Name}\",\"sha256\":\"{a.Hash}\"}}")) + "]}";

    private static readonly string V1 = Release("v1.0.0", CommitA,
        ("app-v1.0.0_portable.zip", Hash1), ("app-v1.0.0_setup.msi", Hash2));
    private static readonly string V2 = Release("v2.0.0", CommitB, ("app-v2.0.0_setup.msi", Hash3));

    private (int Exit, string Output) Check(string list, params string[] releases)
    {
        string listFile = Path.Combine(_folder, "list.txt");
        string stateFile = Path.Combine(_folder, "state.json");
        File.WriteAllText(listFile, list);
        File.WriteAllText(stateFile, "[" + string.Join(",", releases) + "]");
        return Scripts.Run("check_release_hashes.ps1", 120_000, "-List", listFile, "-State", stateFile);
    }

    [Fact]
    public void UntouchedReleasesPassAndTheCountsSayWhatWasCompared()
    {
        (int exit, string output) = Check(GoodList, V2, V1);
        Assert.True(exit == 0, "expected a pass:\n" + output);
        Assert.Contains("PASS: 2 releases, 3 files", output);
    }

    [Fact]
    public void AReplacedFileIsFoundAndNamed()
    {
        string replaced = Release("v1.0.0", CommitA,
            ("app-v1.0.0_portable.zip", Hash1), ("app-v1.0.0_setup.msi", Other));
        (int exit, string output) = Check(GoodList, V2, replaced);
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("v1.0.0: app-v1.0.0_setup.msi is " + Other, output);
        Assert.DoesNotContain("portable", output);
    }

    [Fact]
    public void AMovedTagIsFoundAndSoIsADeletedOne()
    {
        (int exit, string output) = Check(GoodList, V2, V1.Replace(CommitA, CommitB));
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains($"v1.0.0: the tag names {CommitB}, and the list says {CommitA}", output);

        (exit, output) = Check(GoodList, V2, V1.Replace(CommitA, ""));
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("the tag is gone", output);
    }

    [Fact]
    public void ARemovedFileAndAnAddedFileAreFound()
    {
        (int exit, string output) = Check(GoodList, V2,
            Release("v1.0.0", CommitA, ("app-v1.0.0_portable.zip", Hash1)));
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("v1.0.0: app-v1.0.0_setup.msi is gone", output);

        (exit, output) = Check(GoodList, V1,
            Release("v2.0.0", CommitB, ("app-v2.0.0_setup.msi", Hash3), ("extra.exe", Other)));
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("v2.0.0: extra.exe is not in the list", output);
    }

    [Fact]
    public void ADeletedReleaseAndAnUnrecordedReleaseAreFound()
    {
        (int exit, string output) = Check(GoodList, V2);
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("v1.0.0: the release is gone", output);

        // A release someone else published is the file a user would download first.
        (exit, output) = Check(GoodList, Release("v9.9.9", CommitB, ("app-v9.9.9_setup.msi", Other)), V2, V1);
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("v9.9.9: a published release that is not in the list", output);
    }

    [Fact]
    public void AFileGitHubHasNoDigestForIsNotTakenOnTrust()
    {
        (int exit, string output) = Check(GoodList, V1, V2.Replace(Hash3, ""));
        Assert.True(exit == 1, "expected a failure:\n" + output);
        Assert.Contains("has no digest", output);
    }

    [Fact]
    public void NothingToCompareIsNotAPass()
    {
        (int exit, string output) = Check("# only a comment\r\n", V2, V1);
        Assert.True(exit == 1, "an empty list must not read as clean:\n" + output);
        Assert.Contains("cannot verify", output);

        (exit, output) = Check(GoodList);
        Assert.True(exit == 1, "no release read must not read as clean:\n" + output);
        Assert.Contains("cannot verify", output);
    }

    [Theory]
    [InlineData("v1.0.0 aaaa\r\n")]                        // a short commit
    [InlineData("  {H}  orphan.zip\r\n")]                  // a file before any release
    [InlineData("v1.0.0 {C}\r\n  {H} one-space.zip\r\n")]  // not "<hash>  <name>"
    [InlineData("v1.0.0 {C}\r\n  {H}  a.zip\r\nv1.0.0 {C}\r\n")]              // a release twice
    [InlineData("v1.0.0 {C}\r\n  {H}  a.zip\r\n  {H}  a.zip\r\n")]            // a file twice
    public void AListThatDoesNotParseIsRefusedNotSkippedOver(string list)
    {
        (int exit, string output) = Check(list.Replace("{C}", CommitA).Replace("{H}", Hash1), V1);
        Assert.True(exit == 2, "expected a refusal:\n" + output);
    }

    [Fact]
    public void ABadInvocationIsAUsageErrorAndChecksNothing()
    {
        (int Exit, string Output) Run(params string[] arguments) =>
            Scripts.Run("check_release_hashes.ps1", 120_000, arguments);
        Assert.Equal(2, Run("-LocalDir", _folder).Exit);
        Assert.Equal(2, Run("-Only", "v1.0.0").Exit);
        Assert.Equal(2, Run("-Record", "v1.0.0", "-Download").Exit);
        Assert.Equal(2, Run("-State", "x.json", "-Download").Exit);
        Assert.Equal(2, Run("-List", Path.Combine(_folder, "no-such-list.txt")).Exit);
    }

    [Fact]
    public void TheCommittedListHoldsEveryReleaseWithItsFiles()
    {
        // The list the workflow reads: it parses (the script's own grammar), newest first, and no release is
        // without files. 32 releases were published when it was made (v2.6.0 to v3.8.1); the count only grows.
        string[] lines = File.ReadAllLines(RepoPaths.File(Path.Combine("eng", "release-hashes.txt")));
        var release = new Regex(@"^(v\d+\.\d+\.\d+) [0-9a-f]{40}$");
        var file = new Regex(@"^  [0-9a-f]{64}  tmDataQualityAnalyzer-(v\d+\.\d+\.\d+)_\S+$");
        var versions = new System.Collections.Generic.List<Version>();
        string tag = "";
        int files = 0;
        foreach (string line in lines.Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            Match r = release.Match(line);
            if (r.Success)
            {
                Assert.True(versions.Count == 0 || files > 0, tag + " has no files");
                tag = r.Groups[1].Value;
                versions.Add(Version.Parse(tag[1..]));
                files = 0;
                continue;
            }
            Match f = file.Match(line);
            Assert.True(f.Success, "neither a release nor one of its files: " + line);
            Assert.Equal(tag, f.Groups[1].Value);
            files++;
        }
        Assert.True(files > 0, tag + " has no files");
        Assert.True(versions.Count >= 32, $"only {versions.Count} releases are listed");
        Assert.Equal(versions.OrderByDescending(v => v), versions);
        Assert.Contains(new Version(2, 6, 0), versions);
        Assert.Contains(new Version(3, 8, 1), versions);
    }

    [Fact]
    public void TheWorkflowRunsTheCheckWeeklyDownloadsTheFilesAndCanOnlyRead()
    {
        string workflow = File.ReadAllText(
            RepoPaths.File(Path.Combine(".github", "workflows", "release-hashes.yml")));
        Assert.Matches(@"schedule:\s*\r?\n\s*- cron: '\d+ \d+ \* \* \d'", workflow);
        Assert.Matches(@"eng\\check_release_hashes\.ps1 [^\r\n]*-Download\r?\n\s*if \(\$LASTEXITCODE -ne 0\) \{ throw ",
                       workflow);
        Assert.Matches(@"(?m)^permissions:\r?\n  contents: read\r?\n\r?\n", workflow);
        Assert.DoesNotContain(": write", workflow);
    }
}
