using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>Runs one of the repository's scripts in eng\ as the build and the package script do: under Windows
/// PowerShell 5.1 (<c>powershell</c>, never <c>pwsh</c>), with no profile and the execution policy bypassed. Both
/// managed test projects use it (the app's tests link this file, as they do <c>RepoPaths.cs</c>).</summary>
internal static class Scripts
{
    /// <summary>Runs eng\<paramref name="script"/> with <paramref name="arguments"/> and gives back its exit code and
    /// what it wrote (standard output, then standard error). A script still running after
    /// <paramref name="timeoutMs"/> fails the test.</summary>
    public static (int Exit, string Output) Run(string script, int timeoutMs, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo("powershell")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                     RepoPaths.File(Path.Combine("eng", script)) })
            start.ArgumentList.Add(a);
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using Process process = Process.Start(start)!;
        // Both streams are read before waiting, or a full pipe would stop the child.
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(timeoutMs), script + " did not finish");
        return (process.ExitCode, output);
    }

    /// <inheritdoc cref="Run(string, int, IEnumerable{string})"/>
    public static (int Exit, string Output) Run(string script, int timeoutMs, params string[] arguments) =>
        Run(script, timeoutMs, (IEnumerable<string>)arguments);
}
