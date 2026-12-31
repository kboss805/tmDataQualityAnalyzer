using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// Rules about the repository's own files that nothing else would notice until a build, a runner or a release broke on
/// them: the scripts' encoding, the projects' output folders, the test hosts' manifest, the workflow's limits.
/// </summary>
public class RepoFilesTests
{
    // .work is the Sandbox test's payload (copies of the scripts), .wix the WiX extension cache, .vs Visual Studio's.
    private static readonly string[] SkippedFolders =
        { "bin", "obj", "out", "staging", "third_party", "node_modules", ".git", ".claude", ".work", ".wix", ".vs" };

    private static IEnumerable<string> Files(string folder, params string[] patterns)
    {
        string start = Path.Combine(RepoPaths.Root, folder);
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            foreach (string pattern in patterns)
            {
                foreach (string file in Directory.EnumerateFiles(dir, pattern))
                {
                    yield return file;
                }
            }
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                if (!SkippedFolders.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase))
                {
                    pending.Push(sub);
                }
            }
        }
    }

    [Fact]
    public void TheScriptsTheInstallerAndTheWorkflowAreAsciiOnly()
    {
        // Windows PowerShell 5.1 reads a UTF-8 file with no byte-order mark as Windows-1252, so one em dash inside a
        // string decodes to a curly quote that ends it (audit B7: a script that could not even be parsed); the
        // workflow's temp scripts read the same way. The files are plain ASCII, and stay so.
        var offenders = new List<string>();
        foreach (string folder in new[] { "eng", "deploy", ".github" })
        {
            foreach (string file in Files(folder, "*.ps1", "*.psm1", "*.yml", "*.yaml", "*.bat", "*.cmd"))
            {
                byte[] bytes = File.ReadAllBytes(file);
                int at = Array.FindIndex(bytes, b => b > 127);
                if (at >= 0)
                {
                    offenders.Add($"{Path.GetRelativePath(RepoPaths.Root, file)} (byte {at})");
                }
            }
        }
        Assert.True(offenders.Count == 0, "not ASCII: " + string.Join(", ", offenders));
    }

    [Fact]
    public void TheCheckSeesTheFilesItIsMeantToGuard()
    {
        // A walk that found nothing would pass the test above for ever.
        string[] names = Files("eng", "*.ps1").Select(Path.GetFileName).ToArray()!;
        Assert.Contains("env.ps1", names);
        Assert.Contains("mutate.ps1", names);
        Assert.NotEmpty(Files(".github", "*.yml"));
        Assert.NotEmpty(Files("deploy", "*.wxs"));
    }

    /// <summary>The files a line-length rule holds: the source, the tests, the scripts and the build files. Not
    /// the docs, the JSON (the mutant lists' anchors are lines of code), the generated manual or the solution
    /// file.</summary>
    private static readonly string[] CodeFiles =
    {
        "*.cs", "*.cpp", "*.h", "*.ps1", "*.psm1", "*.psd1", "*.py", "*.axaml", "*.wxs", "*.csproj", "*.vcxproj",
        "*.props", "*.targets", "*.yml", "*.manifest", ".clang-tidy", ".clang-format", ".editorconfig", ".gitignore",
    };

    /// <summary>
    /// .editorconfig's max_line_length = 120 was a wish for years: nothing checked it, and 3,800 lines had grown
    /// past it (one change added 35 after new code was meant to keep to it), until every one was wrapped (v3.7.2).
    /// A line may pass 120 only where the format cannot break what it holds: an XML line that is one attribute, a
    /// tag with one attribute, or one element with its text (a newline in a command, a path list or a tooltip
    /// changes it), a YAML line that is one quoted value (a regex), and a doctest case's name, which a failure
    /// prints and a search must find whole.
    /// </summary>
    [Fact]
    public void NoLineOfTheSourceTheTestsTheScriptsOrTheBuildFilesIsLongerThan120Characters()
    {
        var oneAttribute = new Regex(@"^(<[\w.:]+\s+)?[\w.:()-]+=""[^""]*""\s*/?>?$");
        var oneElement = new Regex(@"^<([\w.:]+)>[^<]*</\1>$");
        var oneYamlValue = new Regex(@"^[\w.-]+: '[^']*'$");
        var testCaseName = new Regex(@"^TEST_CASE(_TEMPLATE)?\(""");
        string[] xml = { ".axaml", ".wxs", ".csproj", ".vcxproj", ".props", ".targets", ".manifest" };
        var offenders = new List<string>();
        int files = 0;
        foreach (string file in Files(".", CodeFiles))
        {
            files++;
            string ext = Path.GetExtension(file);
            bool isXml = xml.Contains(ext, StringComparer.OrdinalIgnoreCase);
            bool isYaml = Path.GetFileName(file) == ".clang-tidy" || ext == ".yml";
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length <= 120) continue;
                string line = lines[i].Trim();
                bool allowed = (isXml && (oneAttribute.IsMatch(line) || oneElement.IsMatch(line)))
                               || (isYaml && oneYamlValue.IsMatch(line))
                               || (ext is ".cpp" or ".h" && testCaseName.IsMatch(line));
                if (!allowed)
                {
                    offenders.Add($"{Path.GetRelativePath(RepoPaths.Root, file)}:{i + 1} ({lines[i].Length})");
                }
            }
        }
        Assert.True(files >= 300, $"only {files} files were read: has the walk lost its way?");
        Assert.True(offenders.Count == 0, "longer than 120 characters:" + Environment.NewLine
            + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheMsiSourceAndThePackageScriptsFindWhatTheyNameFromWhereTheyAre()
    {
        // The MSI source names files by $(RepoRoot)\... and nothing but building the package (a release-time step)
        // shows one that no longer resolves: moving deploy/avalonia/ up a level (audit F1) left the installer's
        // release-notes path pointing at a folder above the repository until a compile said so.
        string deploy = Path.Combine(RepoPaths.Root, "deploy");
        string wxs = File.ReadAllText(Path.Combine(deploy, "tmDataQualityAnalyzer.wxs"));
        MatchCollection named = Regex.Matches(wxs, @"\$\(RepoRoot\)\\([^""]+)""");
        Assert.True(named.Count >= 2, "the MSI source names no file under $(RepoRoot): has its layout changed?");
        foreach (Match m in named)
        {
            string path = Path.GetFullPath(Path.Combine(RepoPaths.Root, m.Groups[1].Value));
            Assert.True(File.Exists(path),
                        $"$(RepoRoot)\\{m.Groups[1].Value} resolves to {path}, which does not exist");
        }

        // Every variable the source uses is one the script defines on the wix command line (-d "Name=..."): an
        // unknown one is an error only when the package is built.
        string msiScript = File.ReadAllText(Path.Combine(deploy, "build_msi.ps1"));
        var defined = Regex.Matches(msiScript, @"-d ""(\w+)=").Select(m => m.Groups[1].Value).ToHashSet();
        var used = Regex.Matches(wxs, @"\$\((\w+)\)").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(used.Count >= 4, "the MSI source uses fewer variables than it did: has its layout changed?");
        Assert.True(used.IsSubsetOf(defined),
                    "the MSI source uses $(" + string.Join("), $(", used.Except(defined)) +
                    "), which build_msi.ps1 does not define");

        // The package scripts' root is the folder holding the solution, found from their own: each must walk up
        // exactly as far as it sits below it.
        foreach (string script in new[] { "build_package.ps1", "build_msi.ps1" })
        {
            string text = File.ReadAllText(Path.Combine(deploy, script));
            Match root = Regex.Match(text, @"\$Root = \(Resolve-Path \(Join-Path \$Here '([^']*)'\)\)\.Path");
            Assert.True(root.Success, $"{script} does not set $Root from $Here");
            Assert.True(File.Exists(Path.GetFullPath(Path.Combine(deploy, root.Groups[1].Value, "tmdq.sln"))),
                        $"{script}'s $Root ('{root.Groups[1].Value}' from deploy) is not the folder with tmdq.sln");
        }
    }

    [Fact]
    public void TheMsiOffersTheApplicationForCh10AndC10AndNeverWritesTheDefaultAnotherApplicationMayHold()
    {
        // Windows Installer removes every registry value a package wrote when it is uninstalled (and when the upgrade
        // removes the older product), without looking at whose the value has become. A ProgId with an Extension
        // writes .ch10's DEFAULT value, so an association another application took after ours was installed was
        // deleted by our uninstall (the Sandbox test, step 8b). The MSI lists its ProgID under .ch10\OpenWithProgids
        // instead: a value named for our ProgID, which an uninstall can only remove from us. A ProgId/Extension (or a
        // write of .ch10's default) would bring that back. .c10 is offered the same way, since the application opens
        // both.
        string wxs = File.ReadAllText(Path.Combine(RepoPaths.Root, "deploy", "tmDataQualityAnalyzer.wxs"));
        Assert.DoesNotContain("<Extension", wxs, StringComparison.Ordinal);
        Assert.DoesNotContain("<ProgId", wxs, StringComparison.Ordinal);
        foreach (string ext in new[] { ".ch10", ".c10" })
        {
            Assert.False(Regex.IsMatch(wxs, @"Key=""Software\\Classes\\" + Regex.Escape(ext) + @"""\s"),
                         "the MSI writes a value of the " + ext + " key itself " +
                         "(its default would be an association taken from another application)");
            Assert.Contains(
                @"Key=""Software\Classes\" + ext + @"\OpenWithProgids"" Name=""tmDataQualityAnalyzer.ch10""",
                wxs, StringComparison.Ordinal);
        }
        Assert.Contains(@"Key=""Software\Classes\tmDataQualityAnalyzer.ch10\shell\open\command""",
                        wxs, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMsiInstallsPerUserOrPerMachineAndEveryRegistryWriteFollowsTheInstall()
    {
        // US8.0: a user without admin rights installs, to a folder of their choosing. The package installs per-user or
        // per-machine (the wizard asks "just for me, or everyone"), and its registry writes are HKMU, which is
        // HKLM for an install for all users and HKCU for one user. A write to HKLM would make a per-user install by a
        // standard user fail, and a per-machine folder built from [ProgramFilesFolder] would be the 32-bit Program
        // Files.
        string deploy = Path.Combine(RepoPaths.Root, "deploy");
        string wxs = File.ReadAllText(Path.Combine(deploy, "tmDataQualityAnalyzer.wxs"));
        Assert.Contains("Scope=\"perUserOrMachine\"", wxs, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"<RegistryValue Root=""HK(LM|CU|CR)""", wxs);
        Assert.True(Regex.Count(wxs, @"<RegistryValue Root=""HKMU""") >= 5,
                    "the MSI writes fewer HKMU values than it did: has its layout changed?");
        string wizard = File.ReadAllText(Path.Combine(deploy, "wizard.wxs"));
        Assert.Contains("Value=\"[ProgramFiles64Folder][ApplicationFolderName]\"", wizard, StringComparison.Ordinal);
        Assert.Contains("Value=\"[LocalAppDataFolder]Programs\\[ApplicationFolderName]\"",
                        wizard, StringComparison.Ordinal);

        // WiX writes MSIINSTALLPERUSER=1 for such a package, which makes a silent install from an elevated deployment
        // tool (Group Policy, SCCM, Intune: SYSTEM) per-user, into SYSTEM's profile. The build script takes it out,
        // and checks it.
        string script = File.ReadAllText(Path.Combine(deploy, "build_msi.ps1"));
        Assert.Contains("DELETE FROM `Property` WHERE `Property`=''MSIINSTALLPERUSER''",
                        script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWizardsFirstPageAsksWhoItIsForAndLooksForTheOlderVersionAfterTheChoice()
    {
        // Windows Installer looks for the older version once, before the first page and so before "just for me" or
        // "everyone" is chosen: v4.0.1's wizard left v4.0.0 installed beside it. Every button that leaves the first
        // page sets the scope, drops what the early look found, and only then looks again, in that order. (That the
        // upgrade then works is deploy\sandbox\verify_wizard.ps1's to show, in Windows Sandbox.)
        string deploy = Path.Combine(RepoPaths.Root, "deploy");
        string wxs = File.ReadAllText(Path.Combine(deploy, "tmDataQualityAnalyzer.wxs"));
        Assert.Contains("<UIRef Id=\"InstallWizard\" />", wxs, StringComparison.Ordinal);
        Assert.DoesNotContain("<ui:WixUI", wxs, StringComparison.Ordinal);
        Assert.Contains("(Join-Path $Here 'wizard.wxs')", File.ReadAllText(Path.Combine(deploy, "build_msi.ps1")),
                        StringComparison.Ordinal);

        string wizard = File.ReadAllText(Path.Combine(deploy, "wizard.wxs")).ReplaceLineEndings("\n");
        Assert.Contains("<Show Dialog=\"FirstPage\" Before=\"ProgressDlg\" Condition=\"NOT Installed\" />", wizard,
                        StringComparison.Ordinal);
        Assert.Contains("<RadioButton Value=\"me\"", wizard, StringComparison.Ordinal);
        Assert.Contains("<RadioButton Value=\"everyone\"", wizard, StringComparison.Ordinal);
        Assert.Contains("<Property Id=\"InstallScope\" Value=\"me\" />", wizard, StringComparison.Ordinal);

        const string leaveLoop = "<?foreach LEAVE in Options;InstallForMe;InstallForEveryone ?>";
        int start = wizard.IndexOf(leaveLoop, StringComparison.Ordinal);
        Assert.True(start >= 0, "wizard.wxs does not set the scope up for all three buttons");
        string leave = wizard[start..wizard.IndexOf("<?endforeach?>", start, StringComparison.Ordinal)];
        string[] steps = Regex.Matches(leave, @"(?:Property|Event)=""(\w+)"" Value=""([^""]*)""\s+Order=""(\d+)""")
            .OrderBy(m => int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture))
            .Select(m => m.Groups[1].Value + "=" + m.Groups[2].Value).ToArray();
        Assert.Equal(new[]
        {
            "ALLUSERS={}", "MSIINSTALLPERUSER=1", "ALLUSERS=1", "MSIINSTALLPERUSER={}",
            "APPLICATIONFOLDER=[WixPerUserFolder]", "APPLICATIONFOLDER=[WixPerMachineFolder]",
            "WIX_UPGRADE_DETECTED={}", "WIX_DOWNGRADE_DETECTED={}",
            "DoAction=FindRelatedProducts", "DoAction=MigrateFeatureStates", "ScopeApplied=[InstallScope]",
        }, steps);
    }

    [Fact]
    public void TheFinishPagesLaunchCheckBoxIsTheBoxAloneWithATransparentLabelBesideIt()
    {
        // Windows Installer fills a check box's whole rectangle with the button-face gray, and WiX's ExitDialog makes
        // it 220 x 40 dialog units: a gray block on the white Finish page (the user's hand check of v3.7.2). The build
        // script cuts the check box down to the box and puts the words beside it in a transparent text control,
        // shown when the check box is; it refuses a dialog whose check box is not where WiX 6.0.2 put it.
        string script = File.ReadAllText(Path.Combine(RepoPaths.Root, "deploy", "build_msi.ps1"));
        Assert.Contains("'UPDATE `Control` SET `Width`=10, `Height`=10 '", script, StringComparison.Ordinal);
        Assert.Contains("'WHERE `Dialog_`=''ExitDialog'' AND `Control`=''OptionalCheckBox'''", script,
                        StringComparison.Ordinal);
        Assert.Contains("'VALUES (''ExitDialog'', ''OptionalCheckBoxLabel'', ''Text'', 147, 191, 208, 10, 196610, '",
                        script, StringComparison.Ordinal);
        Assert.Contains("'''[WIXUI_EXITDIALOGOPTIONALCHECKBOXTEXT]'')'", script, StringComparison.Ordinal);
        Assert.Contains("'VALUES (''ExitDialog'', ''OptionalCheckBoxLabel'', ''Show'', '", script,
                        StringComparison.Ordinal);
        Assert.Contains("'''WIXUI_EXITDIALOGOPTIONALCHECKBOXTEXT AND NOT Installed'')'", script,
                        StringComparison.Ordinal);
        Assert.Contains("if ($geometry -ne '135,190,220,40')", script, StringComparison.Ordinal);
        Assert.Contains("($labelRow.IntegerData(1) -band 0x10000) -eq 0", script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWizardsLaunchStartsTheExeFromTheInstallFolderPropertyNotItsFileRow()
    {
        // The Finish page's "Launch" runs in the wizard, which resolves a file's path when it starts (the per-machine
        // folder); "just for me" then changes the APPLICATIONFOLDER property but not that resolved path. A launch by
        // the exe's File row (FileRef, or [#AppExe] in the wizard) after a per-user install looked for the exe in
        // Program Files and failed with nothing shown (return value 1631, found by the user in a v3.5.0 candidate).
        // The path is built from the property at Finish instead. (The shortcuts' [#AppExe] is resolved by the install
        // itself, after the choice, and is right.)
        string wxs = File.ReadAllText(Path.Combine(RepoPaths.Root, "deploy", "tmDataQualityAnalyzer.wxs"));
        Assert.DoesNotMatch(@"<CustomAction Id=""LaunchApplication""[^>]*FileRef=", wxs);
        Assert.Matches(@"<CustomAction Id=""SetLaunchApplicationExe""\s+Property=""LAUNCHAPPLICATIONEXE""\s+"
                       + @"Value=""\[APPLICATIONFOLDER]\\tmDataQualityAnalyzer\.exe""\s*/>", wxs);
        Assert.Contains(@"<CustomAction Id=""LaunchApplication"" Property=""LAUNCHAPPLICATIONEXE""",
                        wxs, StringComparison.Ordinal);
        // The path is set before the launch reads it: both on the Finish button, in that order.
        Assert.Matches(@"Value=""SetLaunchApplicationExe""[^>]*Order=""1""", wxs);
        Assert.Matches(@"Value=""LaunchApplication""[^>]*Order=""2""", wxs);
    }

    [Theory]
    [InlineData("WixUIDialogBmp", "installer_dialog.bmp", 493, 312)]
    [InlineData("WixUIBannerBmp", "installer_banner.bmp", 493, 58)]
    public void TheWizardsPicturesAreOursAtTheSizesItDraws(string variable, string file, int width, int height)
    {
        // The MSI wizard's Welcome/Finish picture and its banner are drawn from the icon's artwork
        // (eng\gen_installer_images.py). Windows Installer stretches a bitmap of another size to the control, so a
        // wrong size is a distorted picture, not an error; and an image it cannot read is the stock WiX picture
        // again. Both are 24-bit, bottom-up BMPs of the control's size.
        string wxs = File.ReadAllText(Path.Combine(RepoPaths.Root, "deploy", "tmDataQualityAnalyzer.wxs"));
        Assert.Contains($@"<WixVariable Id=""{variable}"" Value=""$(RepoRoot)\assets\{file}"" />",
                        wxs, StringComparison.Ordinal);
        byte[] bmp = File.ReadAllBytes(Path.Combine(RepoPaths.Root, "assets", file));
        Assert.Equal((byte)'B', bmp[0]);
        Assert.Equal((byte)'M', bmp[1]);
        Assert.Equal(width, BitConverter.ToInt32(bmp, 18));
        Assert.Equal(height, BitConverter.ToInt32(bmp, 22));
        Assert.Equal(24, BitConverter.ToInt16(bmp, 28));
    }

    [Fact]
    public void EveryDotnetProjectKeepsItsOutputWhereItAlwaysIs()
    {
        // vcvars leaves Platform=x64 in the shell; with AppendPlatformToOutputPath=false a dotnet build puts its output
        // in bin\<Configuration>\ all the same, which is why no script has to clear the variable. Directory.Build.props
        // sets it for every .csproj, and no project sets it back.
        const string Setting = "<AppendPlatformToOutputPath>false</AppendPlatformToOutputPath>";
        string props = File.ReadAllText(RepoPaths.File("Directory.Build.props"));
        Assert.Contains(Setting, props, StringComparison.Ordinal);
        var projects = Files("src", "*.csproj").Concat(Files("tests", "*.csproj")).ToList();
        Assert.True(projects.Count >= 4, "the projects were not found");
        foreach (string project in projects)
        {
            Assert.DoesNotContain("AppendPlatformToOutputPath", File.ReadAllText(project), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheTwoDotnetTestHostsMergeTheSharedUtf8ManifestAndNeitherHasACopy()
    {
        foreach (string project in new[] { "TmDq.Core.Tests", "TmDq.App.Tests" })
        {
            string csproj = File.ReadAllText(RepoPaths.File(Path.Combine("tests", project, project + ".csproj")));
            Assert.Contains("utf8codepage.manifest", csproj);
            Assert.False(File.Exists(Path.Combine(RepoPaths.Root, "tests", project, "app.manifest")),
                         project + " has a manifest of its own");
        }
        Assert.True(File.Exists(RepoPaths.File(Path.Combine("assets", "utf8codepage.manifest"))));
    }

    /// <summary>
    /// A tag such as <c>v7</c> is a name its owner can move to other code, and a workflow that says
    /// <c>uses: actions/checkout@v7</c> runs whatever it names that day, with the repository checked out. A commit
    /// cannot be moved. Every action in every workflow is one of GitHub's own, pinned to a full commit id, with the
    /// version it is in a comment (Dependabot reads and rewrites it); and Dependabot is told to keep them current.
    /// </summary>
    [Fact]
    public void EveryActionIsGitHubsOwnPinnedToACommitAndDependabotKeepsThePinsCurrent()
    {
        var pinned = new Regex(@"^uses: actions/[a-z-]+@[0-9a-f]{40} # v\d+\.\d+\.\d+$");
        int actions = 0;
        string[] workflows = Files(Path.Combine(".github", "workflows"), "*.yml", "*.yaml").ToArray();
        Assert.True(workflows.Length >= 2, $"only {workflows.Length} workflows were read");
        foreach (string workflow in workflows)
        {
            foreach (string line in File.ReadAllLines(workflow).Select(l => l.Trim().TrimStart('-').TrimStart()))
            {
                if (!line.StartsWith("uses:")) continue;
                actions++;
                Assert.True(pinned.IsMatch(line), Path.GetFileName(workflow) + ": not pinned to a commit: " + line);
            }
        }
        Assert.True(actions >= 8, $"only {actions} actions were read: has the workflows' shape changed?");

        string dependabot = File.ReadAllText(RepoPaths.File(Path.Combine(".github", "dependabot.yml")));
        Assert.Matches(@"(?m)^  - package-ecosystem: github-actions\r?\n    directory: /\r?\n", dependabot);
        Assert.Matches(@"(?m)^    cooldown:\r?\n      default-days: [7-9]\r?$", dependabot);
    }

    [Fact]
    public void TheWorkflowLimitsItsRunTimeAndItsToken()
    {
        string ci = File.ReadAllText(RepoPaths.File(Path.Combine(".github", "workflows", "ci.yml")));
        Assert.Matches(@"(?m)^\s+timeout-minutes:\s*\d+\s*$", ci);
        Assert.Matches(@"(?ms)^permissions:\s*\r?\n\s+contents:\s*read\s*$", ci);
    }

    /// <summary>
    /// Branch protection requires the one check <c>ci</c>. Since the suites run in jobs of their own, <c>ci</c> is the
    /// job that waits for them, and it is a gate only while it runs whatever they did: left to the default, a failed
    /// or canceled job skips it, and GitHub counts a skipped required check as passed. A pull request that changes
    /// documentation only runs the <c>docs</c> job in their place, and the gate accepts it for that answer alone.
    /// </summary>
    [Fact]
    public void TheRequiredCheckWaitsForEveryRequiredJobAndRunsWhenOneFailed()
    {
        string workflow = Workflow();
        Match gate = Regex.Match(workflow, @"(?m)^  ci:\n    needs: \[([a-z, -]+)\]\n    if: always\(\)\n");
        Assert.True(gate.Success, "the job `ci` no longer waits for its jobs and runs always");
        string[] needed = gate.Groups[1].Value.Split(", ");
        Assert.Equal(new[] { "changes", "native-release", "managed", "app", "docs" }, needed);
        foreach (string job in needed) Assert.Contains("\n  " + job + ":\n", workflow);
        // The answer has to come from a job that succeeded, and each result is compared with "success": a job that
        // was skipped or canceled fails the check too. The builds are what it expects unless the answer is "false".
        Assert.Contains("          if [ \"$CHANGES\" != \"success\" ]; then\n", workflow);
        Assert.Contains("BUILDS: ${{ needs.native-release.result }} ${{ needs.managed.result }} " +
                        "${{ needs.app.result }}\n", workflow);
        Assert.Contains("          if [ \"$CODE\" = \"false\" ]; then\n            expected=\"$DOCS\"\n" +
                        "          else\n            expected=\"$BUILDS\"\n          fi\n", workflow);
        Assert.Contains("if [ \"$result\" != \"success\" ]; then", workflow);
        // Every job but `changes` and the gate runs on one answer, so a missing condition runs a job for both.
        foreach (string job in new[] { "native-release", "managed", "app", "native-debug", "native-asan", "fuzz" })
        {
            Assert.Contains("\n  " + job + ":\n    needs: changes\n    if: needs.changes.outputs.code == 'true'\n",
                            workflow);
        }
        Assert.Contains("\n  docs:\n    needs: changes\n    if: needs.changes.outputs.code == 'false'\n", workflow);
        // And every suite the check stood for is in one of those jobs; the docs job runs the checks that read docs.
        string required = workflow[..workflow.IndexOf("\n  docs:\n", StringComparison.Ordinal)];
        foreach (string script in new[] { "check_release_consistency", "check_scripts", "build_core_dll", "test_native",
                                          "test_dotnet", "test_app", "check_aot" })
        {
            Assert.Contains(@"-File eng\" + script + ".ps1", required);
        }
        string docs = workflow[workflow.IndexOf("\n  docs:\n", StringComparison.Ordinal)..
                               workflow.IndexOf("\n  ci:\n", StringComparison.Ordinal)];
        Assert.Contains(@"-File eng\check_release_consistency.ps1", docs);
        Assert.Contains(@"-File eng\test_dotnet.ps1 -Configuration Release -RepoFilesOnly", docs);
        Assert.Contains("'-class', 'TmDq.Core.Tests." + nameof(RepoFilesTests) + "'",
                        File.ReadAllText(RepoPaths.File(Path.Combine("eng", "test_dotnet.ps1"))));
    }

    /// <summary>
    /// The pattern the <c>changes</c> job calls documentation, read from the workflow and run here: a pull request
    /// whose every file matches it skips the builds and the suites, so it must match only files nothing builds from,
    /// ships or reads but the checks the <c>docs</c> job runs. The manual (HTML, compiled into the app) and its figures
    /// are not documentation here, nor a Markdown file anywhere else.
    /// </summary>
    [Theory]
    [InlineData("docs/guide.md", true)]
    [InlineData("docs/changelog.md", true)]
    [InlineData("docs/future_plans/README.md", true)]
    [InlineData(".claude/CLAUDE.md", true)]
    [InlineData(".claude/skills/cut-release/SKILL.md", true)]
    [InlineData("README.md", true)]
    [InlineData("SECURITY.md", true)]
    [InlineData("assets/usermanual.html", false)]
    [InlineData("docs/manual/walkthroughs.html", false)]
    [InlineData("docs/manual_images/remove-files-dialog.png", false)]
    [InlineData("docs/manual_images/rendered-version.txt", false)]
    [InlineData("third_party/doctest/README.md", false)]
    [InlineData("tests/fuzz/seeds/toml/notes.md", false)]
    [InlineData(".github/workflows/ci.yml", false)]
    [InlineData("eng/test_dotnet.ps1", false)]
    [InlineData("docs/guide.md.bak", false)]
    [InlineData("README.mdx", false)]
    public void OnlyMarkdownAtTheRootOrUnderDocsOrClaudeIsDocumentationToTheWorkflow(string path, bool documentation)
    {
        Match pattern = Regex.Match(Workflow(), @"grep -v -E '([^']+)' \| grep -c \. \|\| true\)\n");
        Assert.True(pattern.Success, "the `changes` job no longer reads its pattern the way this test does");
        Assert.Equal(documentation, Regex.IsMatch(path, pattern.Groups[1].Value));
    }

    [Fact]
    public void ARenamedFileCountsUnderItsOldNameToo()
    {
        // GitHub lists a renamed file under its new name. Without the old one, src/X.cs renamed to docs/X.md is a
        // change to documentation, and a pull request that takes source out of the build is never built.
        Assert.Contains("--jq '.[] | .filename, (.previous_filename // empty)')\n", Workflow());
    }

    private static string Workflow() =>
        File.ReadAllText(RepoPaths.File(Path.Combine(".github", "workflows", "ci.yml"))).Replace("\r\n", "\n");

    /// <summary>
    /// <c>eng\ci_local.ps1</c> runs here what the workflow runs, so a push can be checked on this machine before the
    /// hosted run. It is only as good as its list: a step added to ci.yml and not to the script would pass here and
    /// fail there. The two lists, script by script and configuration by configuration, in order, are the same.
    /// </summary>
    [Fact]
    public void TheLocalCiRunsTheStepsTheWorkflowRunsInTheSameOrder()
    {
        string workflow = File.ReadAllText(RepoPaths.File(Path.Combine(".github", "workflows", "ci.yml")));
        string local = File.ReadAllText(RepoPaths.File(Path.Combine("eng", "ci_local.ps1")));

        // The workflow builds the core in a loop over its configurations; a step that says $cfg runs once for each.
        Match loop = Regex.Match(workflow, @"foreach \(\$cfg in ((?:'\w+'(?:, )?)+)\)");
        Assert.True(loop.Success, "ci.yml no longer loops over the core's configurations the way this test reads it");
        string[] configurations = Regex.Matches(loop.Groups[1].Value, @"'(\w+)'")
                                       .Select(m => m.Groups[1].Value).ToArray();

        var inWorkflow = new List<string>();
        // A step under AddressSanitizer (-Sanitize, the native-asan job) is a step of its own.
        foreach (Match m in Regex.Matches(workflow,
                                          @"-File eng\\(\w+)\.ps1(?: -Configuration (\$cfg|\w+))?"
                                          + @"( -Sanitize)?( -Replay)?"))
        {
            string step = m.Groups[1].Value;
            string configuration = m.Groups[2].Value;
            string sanitize = m.Groups[3].Value + m.Groups[4].Value;
            if (configuration == "$cfg") inWorkflow.AddRange(configurations.Select(c => step + " -Configuration " + c));
            else inWorkflow.Add((configuration.Length == 0 ? step : step + " -Configuration " + configuration)
                                + sanitize);
        }

        // The workflow's jobs each have a runner, so the `app` job builds the Release core the `managed` job also
        // builds; here one build serves both, and a step the workflow repeats is one step.
        inWorkflow = inWorkflow.Distinct().ToList();

        const string localStep =
            @"(?m)^Invoke-CiStep '[^']+' 'eng\\(\w+)\.ps1'"
            + @"(?: '(?:-Configuration (\w+)( -Sanitize)?)?( ?-Replay)?[^']*')?";
        var inLocal = Regex.Matches(local, localStep)
                           .Select(m => (m.Groups[2].Length == 0
                                             ? m.Groups[1].Value
                                             : m.Groups[1].Value + " -Configuration " + m.Groups[2].Value)
                                        + m.Groups[3].Value
                                        + (m.Groups[4].Value.Length == 0 ? "" : " -Replay"))
                           .ToList();

        Assert.True(inWorkflow.Count >= 6,
                    "read only " + inWorkflow.Count + " steps from ci.yml: has its command shape changed?");
        Assert.Equal(inWorkflow, inLocal);
    }

    [Fact]
    public void NoFileButTheProjectsOwnIsNamedClaudeMdWhereClaudeCodeWouldLoadItAsInstructions()
    {
        // Claude Code loads a file named CLAUDE.md as instructions the first time anything under its folder is read,
        // and Windows' case-insensitive names make "claude.md" one too: docs/claude.md put its 81 KB into every
        // session (and every subagent) that opened a file in docs (audit T4). The developer guide is docs/guide.md;
        // the instructions are .claude/CLAUDE.md, and nothing else may carry the name.
        var offenders = Files(".", "*.md")
            .Where(f => string.Equals(Path.GetFileName(f), "claude.md", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(RepoPaths.Root, f))
            .ToList();
        Assert.True(offenders.Count == 0,
                    "named like Claude Code's instructions file: " + string.Join(", ", offenders));
        Assert.True(File.Exists(RepoPaths.File(Path.Combine("docs", "guide.md"))),
                    "the developer guide is not where the docs say");
    }

    [Fact]
    public void TheDocumentationLinksToFilesThatAreThereAndKeepsItsFencesAndHeadingsInOrder()
    {
        // A markdown lint of the rules that are objectively right (a link that goes nowhere, a fence left open so the
        // rest of the page is code, a tab, a heading that skips a level), held here so CI needs no second toolchain
        // (audit T11). The changelog and docs\records are kept as they were written, and their links and layout are
        // of their day.
        var problems = new List<string>();
        string[] files = DocumentationFiles().ToArray();
        Assert.Contains(files, f => f.EndsWith("guide.md", StringComparison.Ordinal));
        Assert.Contains(files, f => f.EndsWith("README.md", StringComparison.Ordinal));
        foreach (string file in files)
        {
            string name = Path.GetRelativePath(RepoPaths.Root, file);
            string[] lines = File.ReadAllLines(file);
            bool inFence = false;
            int fences = 0, h1 = 0, previous = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (Regex.IsMatch(line, @"^\s*(```|~~~)"))
                {
                    inFence = !inFence;
                    fences++;
                    continue;
                }
                if (inFence) continue;
                if (line.Contains('\t')) problems.Add($"{name}:{i + 1}: a tab");
                Match heading = Regex.Match(line, @"^(#{1,6})\s");
                if (heading.Success)
                {
                    int level = heading.Groups[1].Length;
                    if (level == 1) h1++;
                    if (previous > 0 && level > previous + 1)
                        problems.Add($"{name}:{i + 1}: a heading jumps from level {previous} to {level}");
                    previous = level;
                }
                foreach (Match link in Regex.Matches(line, @"\]\(([^)\s]+)\)"))
                {
                    string target = link.Groups[1].Value;
                    if (Regex.IsMatch(target, @"^(https?:|mailto:|#)")) continue;
                    string path = Uri.UnescapeDataString(target.Split('#')[0]);
                    if (path.Length == 0) continue;
                    string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, path));
                    if (!File.Exists(full) && !Directory.Exists(full))
                        problems.Add($"{name}:{i + 1}: the link {target} goes to nothing");
                }
            }
            if (fences % 2 != 0) problems.Add($"{name}: a code fence is never closed");
            if (h1 > 1) problems.Add($"{name}: {h1} top-level headings");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static IEnumerable<string> DocumentationFiles()
    {
        yield return RepoPaths.File("README.md");
        yield return RepoPaths.File("SECURITY.md");
        foreach (string root in new[] { "docs", ".claude" })
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, root), "*.md",
                                                             SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(RepoPaths.Root, file).Replace('\\', '/');
                if (relative == "docs/changelog.md" ||
                    relative.StartsWith("docs/records/", StringComparison.Ordinal)) continue;
                if (relative.StartsWith(".claude/worktrees/", StringComparison.Ordinal)) continue;
                yield return file;
            }
        }
    }

    [Fact]
    public void NoScriptButCommonPs1TypesTheTargetFrameworkOrTheImportAllowList()
    {
        // The target framework names the folder a test exe is in, and the import allow-list is what makes a new
        // dependency of the DLL a decision: each lives in eng\common.ps1 (audit A5), where a change reaches every
        // script that reads it.
        string[] literals = { "net10.0", "KERNEL32|WS2_32" };
        var offenders = new List<string>();
        foreach (string folder in new[] { "eng", "deploy" })
        {
            foreach (string file in Files(folder, "*.ps1"))
            {
                if (Path.GetFileName(file) == "common.ps1") continue;
                string text = File.ReadAllText(file);
                foreach (string literal in literals)
                {
                    if (text.Contains(literal, StringComparison.Ordinal))
                        offenders.Add($"{Path.GetRelativePath(RepoPaths.Root, file)} has {literal}");
                }
            }
        }
        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
        string common = File.ReadAllText(RepoPaths.File(Path.Combine("eng", "common.ps1")));
        Assert.Contains("net10.0", common);
        Assert.Contains("KERNEL32|WS2_32", common);
    }

    [Fact]
    public void EveryKeptMutantStillNamesTextThatIsInItsFileExactlyOnce()
    {
        // A kept list (eng\mutants) is a regression check only while each mutant's "old" text is still in its file:
        // after a rename or a re-indent eng\mutate.ps1 answers NO-MATCH and checks nothing, and nobody is told. 28 of
        // 155 had gone that way (the follow-up audit of 2026-11-16), most of them in one re-indent. A change that
        // moves the text a mutant names now fails here, and the list is re-anchored in the same change.
        // eng\mutate.ps1 sets TMDQ_MUTATING while a mutant is applied: the mutant has taken its own text out, so this
        // would fail for every managed mutant and "catch" it whatever the real tests said.
        Assert.SkipWhen(Environment.GetEnvironmentVariable("TMDQ_MUTATING") == "1",
                        @"a mutant is applied (eng\mutate.ps1)");
        string[] lists = Directory.GetFiles(Path.Combine(RepoPaths.Root, "eng", "mutants"), "*.json");
        Assert.True(lists.Length >= 16, "the mutant lists were not found");
        var problems = new List<string>();
        int mutants = 0;
        foreach (string list in lists)
        {
            string name = Path.GetFileName(list);
            // Strict JSON: a raw line break inside a string (one list had one) is refused here as a stricter reader
            // would.
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(list));
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement mutant in document.RootElement.GetProperty("mutants").EnumerateArray())
            {
                mutants++;
                string id = mutant.GetProperty("id").GetString()!;
                string file = mutant.GetProperty("file").GetString()!;
                string old = mutant.GetProperty("old").GetString()!.ReplaceLineEndings("\n");
                string replacement = mutant.GetProperty("new").GetString()!.ReplaceLineEndings("\n");
                if (!ids.Add(id)) problems.Add($"{name} {id}: the id is used twice");
                if (old.Length == 0 || old == replacement) problems.Add($"{name} {id}: the mutant changes nothing");
                string path = Path.Combine(RepoPaths.Root, file.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path))
                {
                    problems.Add($"{name} {id}: {file} does not exist");
                    continue;
                }
                int found = Occurrences(File.ReadAllText(path).ReplaceLineEndings("\n"), old);
                if (found != 1) problems.Add($"{name} {id}: its old text is in {file} {found} times");
            }
        }
        Assert.True(mutants >= 170, $"only {mutants} mutants were read");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems) + Environment.NewLine
            + @"A mutant whose text was only re-indented is re-anchored by eng\mutants_reanchor.ps1 -Apply; "
            + @"the rest are yours.");
    }

    [Fact]
    public void EveryClassFilterOfAKeptManagedOrAppMutantListNamesATestClassOrMethodThatIsThere()
    {
        // A filter that matches nothing runs no test, so a renamed or split class leaves its list checking nothing
        // until a release finds it. Native lists have the same guard below.
        var problems = new List<string>();
        int filters = 0;
        foreach (string list in Directory.GetFiles(Path.Combine(RepoPaths.Root, "eng", "mutants"), "*.json"))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(list));
            JsonElement root = document.RootElement;
            string suite = root.GetProperty("suite").GetString()!;
            if (suite == "native") continue;
            string folder = suite == "app" ? "TmDq.App.Tests" : "TmDq.Core.Tests";
            var argSets = new List<JsonElement>();
            if (root.TryGetProperty("args", out JsonElement top)) argSets.Add(top);
            foreach (JsonElement mutant in root.GetProperty("mutants").EnumerateArray())
            {
                if (mutant.TryGetProperty("args", out JsonElement own)) argSets.Add(own);
            }

            foreach (string[] args in argSets.Select(a => a.EnumerateArray().Select(x => x.GetString()!).ToArray()))
            {
                for (int i = 0; i + 1 < args.Length; i++)
                {
                    if (args[i] is not ("-class" or "-class-" or "-method" or "-method-")) continue;
                    filters++;
                    bool method = args[i].StartsWith("-method", StringComparison.Ordinal);
                    if (!TestIsThere(folder, args[i + 1], method))
                    {
                        problems.Add($"{Path.GetFileName(list)}: {args[i]} {args[i + 1]}");
                    }
                }
            }
        }

        Assert.True(filters >= 100, $"only {filters} filters were read");
        Assert.True(problems.Count == 0, "names no test: " + string.Join(" | ", problems.Distinct()));
    }

    /// <summary>Whether <paramref name="name"/> (a full class name, or class and method; xunit's '*' allowed) is in
    /// the sources of <paramref name="folder"/>.</summary>
    private static bool TestIsThere(string folder, string name, bool method)
    {
        string[] parts = name.Split('.');
        string type = method ? parts[^2] : parts[^1];
        string pattern = "^" + Regex.Escape(type).Replace(@"\*", ".*") + "$";
        foreach (string file in Files(Path.Combine("tests", folder), "*.cs"))
        {
            string text = File.ReadAllText(file);
            bool declares = Regex.Matches(text, @"\bclass\s+(\w+)")
                                 .Any(m => Regex.IsMatch(m.Groups[1].Value, pattern));
            if (!declares) continue;
            if (!method || parts[^1].Contains('*') ||
                Regex.IsMatch(text, @"\b" + Regex.Escape(parts[^1]) + @"\s*[<(]"))
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void EveryRunTheSoakMarksCommittedReadsOnlyCommittedRecordingsAndNoOtherDoes()
    {
        // eng\run_soak.ps1 -Committed is CI's export comparison: a run marked wrongly would be left out of it
        // unnoticed, or fail the job for a recording only one machine has.
        var tracked = new HashSet<string>(StringComparer.Ordinal);
        using (var git = Process.Start(new ProcessStartInfo("git", "ls-files tests/data")
        {
            WorkingDirectory = RepoPaths.Root,
            RedirectStandardOutput = true,
        })!)
        {
            while (git.StandardOutput.ReadLine() is { } line) tracked.Add(line["tests/data/".Length..]);
            git.WaitForExit();
            Assert.Equal(0, git.ExitCode);
        }

        Assert.NotEmpty(tracked);
        using JsonDocument manifest = JsonDocument.Parse(
            File.ReadAllText(RepoPaths.File(Path.Combine("tests", "TmDq.App.Tests", "Soak", "soak.json"))));
        var problems = new List<string>();
        int committed = 0;
        foreach (JsonElement run in manifest.RootElement.GetProperty("runs").EnumerateArray())
        {
            var aliases = run.TryGetProperty("aliases", out JsonElement a)
                ? a.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)
                : new Dictionary<string, string>();
            bool here = Recordings(run).All(r => tracked.Contains(aliases.GetValueOrDefault(r, r)));
            bool marked = run.GetProperty("committed").GetBoolean();
            if (marked) committed++;
            if (here != marked) problems.Add($"{run.GetProperty("name").GetString()}: committed should be {here}");
        }

        Assert.True(committed >= 20, $"only {committed} runs are committed");
        Assert.True(problems.Count == 0, string.Join(" | ", problems));
    }

    private static IEnumerable<string> Recordings(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Array) return node.EnumerateArray().SelectMany(Recordings);
        if (node.ValueKind != JsonValueKind.Object) return [];
        return node.EnumerateObject().SelectMany(p => p.Name switch
        {
            "recording" => [p.Value.GetString()!],
            "recordings" => p.Value.EnumerateArray().Select(x => x.GetString()!),
            _ => Recordings(p.Value),
        });
    }

    [Fact]
    public void EveryNativeTestCaseIsNamedForItsSuiteAndSaysWhatItHoldsInWords()
    {
        // The native cases are named "<Suite>: <what it holds, as words>" (the write-test skill): the name is what a
        // failure and a mutation check's filter report. A third of them were identifiers (Abi:
        // theStructLayoutsArePinned, Constants: uiSamplePeriods) or had no suite (the follow-up audit's C7).
        List<string> names = NativeTestCaseNames();
        var problems = names.Where(n => !Regex.IsMatch(n, @"^[A-Za-z][A-Za-z0-9 ]*: \S+ \S+")).ToList();
        Assert.True(names.Count >= 500, $"only {names.Count} test cases were read");
        Assert.True(problems.Count == 0, "not '<Suite>: <words>': " + string.Join(" | ", problems));
    }

    [Fact]
    public void EveryTestCaseFilterOfAKeptNativeMutantListStillMatchesACase()
    {
        // A filter that matches nothing runs no test, so the mutants of its list all SURVIVE or all say nothing ran.
        // Renaming a case (the audit's C7 did, 90 of them) must re-anchor the filters that name it, in the same change.
        List<string> names = NativeTestCaseNames();
        var problems = new List<string>();
        int filters = 0;
        foreach (string list in Directory.GetFiles(Path.Combine(RepoPaths.Root, "eng", "mutants"), "*.json"))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(list));
            JsonElement root = document.RootElement;
            if (root.GetProperty("suite").GetString() != "native")
            {
                continue;
            }

            var argSets = new List<JsonElement>();
            if (root.TryGetProperty("args", out JsonElement top)) argSets.Add(top);
            foreach (JsonElement mutant in root.GetProperty("mutants").EnumerateArray())
            {
                if (mutant.TryGetProperty("args", out JsonElement own)) argSets.Add(own);
            }

            foreach (string arg in argSets.SelectMany(a => a.EnumerateArray()).Select(a => a.GetString()!)
                                          .Where(a => a.StartsWith("-tc=", StringComparison.Ordinal)).Distinct())
            {
                foreach (string pattern in arg[4..].Split(','))
                {
                    filters++;
                    // doctest's wildcard: '*' and '?', and the case of the letters does not count.
                    var wildcard = new Regex("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                                             RegexOptions.IgnoreCase);
                    if (!names.Any(wildcard.IsMatch)) problems.Add($"{Path.GetFileName(list)}: -tc={pattern}");
                }
            }
        }

        Assert.True(filters >= 10, $"only {filters} filters were read");
        Assert.True(problems.Count == 0, "matches no test case: " + string.Join(" | ", problems));
    }

    private static List<string> NativeTestCaseNames()
    {
        var names = new List<string>();
        foreach (string file in Directory.GetFiles(Path.Combine(RepoPaths.Root, "tests", "core"), "*.cpp"))
        {
            foreach (string line in File.ReadAllLines(file))
            {
                Match m = Regex.Match(line, @"^\s*TEST_CASE(?:_TEMPLATE)?\(""([^""]*)""");
                if (m.Success) names.Add(m.Groups[1].Value);
            }
        }

        return names;
    }

    [Theory]
    [InlineData("abcabc", "bc", 2)]
    [InlineData("aaaa", "aa", 3)]          // overlapping too: "exactly once" must not miss a second place
    [InlineData("abc", "x", 0)]
    public void OccurrencesAreCountedWhereverTheyStart(string text, string part, int expected) =>
        Assert.Equal(expected, Occurrences(text, part));

    private static int Occurrences(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
