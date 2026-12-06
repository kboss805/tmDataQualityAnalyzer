using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// eng\mutants_reanchor.ps1: a kept mutant whose text was re-indented is re-anchored, its edit carried onto the text
/// as the file has it now, and every other mutant that matches nothing (or more than once) is named and left, never
/// guessed at. Each case runs the real script on a tree of its own (a source file and a list under eng\mutants), as a
/// person runs it. The cases come from the repository's history: #316 re-anchored 28 mutants by hand after a
/// re-indent, and the script makes the same 21 of them that were re-indents, byte for byte; #437's fold left 21 whose
/// mutated text was rewritten, and a search for the closest text put one of them on a line of the same shape in
/// another method, which is why it does no such search.
/// </summary>
public sealed class MutantReanchorTests : IDisposable
{
    private readonly string _root = TempFiles.NewPath("reanchor");

    public MutantReanchorTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        Directory.CreateDirectory(Path.Combine(_root, "eng", "mutants"));
    }

    public void Dispose() => TempFiles.DeleteDirectory(_root, recursive: true);

    private string Source => Path.Combine(_root, "src", "a.cs");

    private string ListPath => Path.Combine(_root, "eng", "mutants", "x.json");

    /// <summary>A list of one or more mutants of src/a.cs, as the kept lists write them: CRLF, two-space indents, \n
    /// escapes.</summary>
    private static string List(params (string Id, string Old, string New)[] mutants)
    {
        var text = new StringBuilder("{\r\n  \"suite\": \"app\",\r\n  \"mutants\": [\r\n");
        for (int i = 0; i < mutants.Length; i++)
        {
            text.Append("    {\r\n      \"id\": \"").Append(mutants[i].Id).Append("\",\r\n");
            text.Append("      \"file\": \"src/a.cs\",\r\n");
            text.Append("      \"old\": \"").Append(Escape(mutants[i].Old)).Append("\",\r\n");
            text.Append("      \"new\": \"").Append(Escape(mutants[i].New)).Append("\",\r\n");
            text.Append("      \"expect\": \"caught\",\r\n      \"note\": \"a <note> & its words\"\r\n    }");
            text.Append(i < mutants.Length - 1 ? ",\r\n" : "\r\n");
        }
        return text.Append("  ]\r\n}\r\n").ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");

    private static string Quoted(string s) => "\"" + Escape(s) + "\"";

    private (int Exit, string Output) Run(params string[] arguments)
    {
        var start = new ProcessStartInfo("powershell")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in new[]
                 {
                     "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                     RepoPaths.File(Path.Combine("eng", "mutants_reanchor.ps1")), "-Root", _root
                 })
            start.ArgumentList.Add(a);
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using Process process = Process.Start(start)!;
        // Both streams are read before waiting, or a full pipe would stop the child.
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(120_000), "the re-anchor script did not finish");
        return (process.ExitCode, output);
    }

    [Fact]
    public void AReIndentedMutantIsReAnchoredAndOnlyItsOldAndNewChangeInTheList()
    {
        // Moved out a level (moved in, the old text would still be inside the new line, and the mutant still in
        // place). The quotes in the code are escaped in the list, and the script must read past them and write them
        // back escaped.
        File.WriteAllText(Source,
                          "class A\r\n{\r\n    void F()\r\n    {\r\n" +
                          "    if (ready) Go(\"now\");\r\n    }\r\n}\r\n");
        string before = List(("K1", "        if (ready) Go(\"now\");", "        if (!ready) Go(\"now\");"));
        File.WriteAllText(ListPath, before);

        (int exit, string output) = Run("-Apply");

        Assert.True(exit == 0, output);
        Assert.Contains("K1: re-indented", output);
        string expected = before
            .Replace(Quoted("        if (ready) Go(\"now\");"), Quoted("    if (ready) Go(\"now\");"))
            .Replace(Quoted("        if (!ready) Go(\"now\");"), Quoted("    if (!ready) Go(\"now\");"));
        Assert.NotEqual(before, expected);
        // Every other byte as it was: the CRLF line endings, the indents, the note's < > and & (not escaped as <).
        Assert.Equal(expected, File.ReadAllText(ListPath));
    }

    [Fact]
    public void AMutantThatDeletesALineTakesTheLineAloneAndNotTheIndentOfTheNext()
    {
        // The case #316's re-indent was full of: deleting "    x();\n" must leave the next line's indent where it is.
        File.WriteAllText(Source, "void F()\n{\n  Prepare();\n  Go();\n}\n");
        File.WriteAllText(ListPath, List(("D1", "    Prepare();\n", "")));

        (int exit, string output) = Run("-Apply");

        Assert.True(exit == 0, output);
        string list = File.ReadAllText(ListPath);
        Assert.Contains("\"old\": \"  Prepare();\\n\",", list);
        Assert.Contains("\"new\": \"\",", list);
    }

    [Fact]
    public void LinesAMutantAddsMoveWithTheReIndent()
    {
        // #316's M3: a mutant that swaps two lines. Both lines moved four spaces in, so the swapped ones are written
        // four in too.
        File.WriteAllText(Source, "void F()\n{\n            First();\n            Second();\n}\n");
        File.WriteAllText(ListPath,
                          List(("M3", "        First();\n        Second();", "        Second();\n        First();")));

        (int exit, string output) = Run("-Apply");

        Assert.True(exit == 0, output);
        string list = File.ReadAllText(ListPath);
        Assert.Contains("\"old\": \"            First();\\n            Second();\",", list);
        Assert.Contains("\"new\": \"            Second();\\n            First();\",", list);
    }

    [Fact]
    public void ARewrittenMutantIsLeftEvenBesideALineOfTheSameShape()
    {
        // The guess this script refuses to make: Paint(added) in another method is all but the line the mutant named,
        // which now reads RecolorAll(); a mutant moved onto it would test other code than it says and still be caught.
        File.WriteAllText(Source,
                          "void Add()\n{\n    Paint(added, colors);\n    Commit();\n}\n" +
                          "void Recolor()\n{\n    RecolorAll();\n}\n");
        string before = List(("RF3", "    Paint(series, colors);\n    Commit();", "    Paint(series, colors);"));
        File.WriteAllText(ListPath, before);

        (int exit, string output) = Run("-Apply");

        Assert.Equal(1, exit);
        Assert.Contains("RF3: LEFT FOR YOU", output);
        Assert.Contains("rewritten or moved", output);
        Assert.Equal(before, File.ReadAllText(ListPath));
    }

    [Fact]
    public void AMutantWhoseTextIsInItsFileTwiceIsLeftForItsAuthor()
    {
        File.WriteAllText(Source, "void F()\n{\n    Go();\n    Go();\n}\n");
        string before = List(("T1", "    Go();", "    Stop();"));
        File.WriteAllText(ListPath, before);

        (int exit, string output) = Run("-Apply");

        Assert.Equal(1, exit);
        Assert.Contains("T1: LEFT FOR YOU - its old text is in src/a.cs 2 times: widen it", output);
        Assert.Equal(before, File.ReadAllText(ListPath));
    }

    [Fact]
    public void AReIndentFoundTwiceIsLeftAsWell()
    {
        // Two re-indented copies: which one the mutant meant is not the script's to choose.
        File.WriteAllText(Source, "void F()\n{\n  Go();\n   Go();\n}\n");
        string before = List(("T2", "    Go();", "    Stop();"));
        File.WriteAllText(ListPath, before);

        (int exit, string output) = Run("-Apply");

        Assert.Equal(1, exit);
        Assert.Contains("T2: LEFT FOR YOU - its old text is in src/a.cs 2 times with its spacing changed", output);
        Assert.Equal(before, File.ReadAllText(ListPath));
    }

    [Fact]
    public void LineBreaksAreNotWhitespaceItMayChange()
    {
        // A line rewrapped onto two is not a re-indent: the same words on other lines may be other code.
        File.WriteAllText(Source, "void F()\n{\n    Go(a,\n       b);\n}\n");
        File.WriteAllText(ListPath, List(("W1", "    Go(a, b);", "    Go(b, a);")));

        (int exit, string output) = Run();

        Assert.Equal(1, exit);
        Assert.Contains("W1: LEFT FOR YOU", output);
    }

    [Fact]
    public void AMutantThatOnlyChangedTheSpacingIsLeftAsChangingNothing()
    {
        // Its edit was the indent the file has now: carried onto the text found it would be that text, a mutant that
        // mutates nothing, which eng\mutate.ps1 reports as survived.
        File.WriteAllText(Source, "void F()\n{\n  Go();\n}\n");
        string before = List(("S1", "    Go();", "  Go();"));
        File.WriteAllText(ListPath, before);

        (int exit, string output) = Run("-Apply");

        Assert.Equal(1, exit);
        Assert.Contains("S1: LEFT FOR YOU - carried onto the re-indented text it would change nothing", output);
        Assert.Equal(before, File.ReadAllText(ListPath));
    }

    [Fact]
    public void AListThatBeginsWithAByteOrderMarkKeepsIt()
    {
        File.WriteAllText(Source, "void F()\n{\n  Go();\n}\n");
        byte[] mark = [0xEF, 0xBB, 0xBF];
        File.WriteAllBytes(ListPath, [.. mark, .. Encoding.UTF8.GetBytes(List(("B1", "    Go();", "    Stop();")))]);

        (int exit, string output) = Run("-Apply");

        Assert.True(exit == 0, output);
        byte[] written = File.ReadAllBytes(ListPath);
        Assert.Equal(mark, written[..3]);
        Assert.NotEqual(0xEF, written[3]);   // one mark, not two
        Assert.Contains("\"old\": \"  Go();\",", Encoding.UTF8.GetString(written, 3, written.Length - 3));
    }

    [Fact]
    public void WithoutApplyNothingIsWrittenAndTheRerunIsNamed()
    {
        File.WriteAllText(Source, "void F()\n{\n  Go();\n}\n");
        string before = List(("P1", "    Go();", "    Stop();"), ("P2", "void F()", "void G()"));
        File.WriteAllText(ListPath, before);

        (int exit, string output) = Run();

        Assert.True(exit == 0, output);
        Assert.Contains("P1: re-indented", output);
        Assert.DoesNotContain("P2", output);   // in its file once: nothing to do
        Assert.Contains(@"eng\mutate.ps1 -List eng\mutants\x.json -Only P1", output);
        Assert.Contains("run with -Apply to write them", output);
        Assert.Equal(before, File.ReadAllText(ListPath));
    }

    [Fact]
    public void AListWhoseMutantsAllMatchIsSaidToAndExitsZero()
    {
        File.WriteAllText(Source, "void F()\n{\n    Go();\n}\n");
        File.WriteAllText(ListPath, List(("Z1", "    Go();", "    Stop();")));

        (int exit, string output) = Run();

        Assert.True(exit == 0, output);
        Assert.Contains("Every kept mutant still names text that is in its file exactly once.", output);
    }

    [Fact]
    public void TheRepositorysOwnListsAllMatch()
    {
        // The script on this repository's lists, as a release would run it: RepoFilesTests already holds every anchor,
        // so this says the script reads the real lists' shapes (CRLF, escapes, every key order) and finds nothing to
        // do.
        var start = new ProcessStartInfo("powershell")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in new[]
                 {
                     "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                     RepoPaths.File(Path.Combine("eng", "mutants_reanchor.ps1"))
                 })
            start.ArgumentList.Add(a);
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(300_000), "the re-anchor script did not finish");
        Assert.SkipWhen(Environment.GetEnvironmentVariable("TMDQ_MUTATING") == "1",
                        @"a mutant is applied (eng\mutate.ps1)");
        Assert.True(process.ExitCode == 0, output);
        Assert.Contains("exactly once", output);
    }
}
