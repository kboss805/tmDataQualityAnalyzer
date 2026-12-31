using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>Runs one test class in a child process of this same executable (same UTF-8 manifest, same xunit), for what
/// is the whole process's: the DLLs it has loaded, where it searches for them.</summary>
internal static class ChildTests
{
    /// <summary>Requires <paramref name="probe"/>'s one test to run there, with <paramref name="environment"/> set, and
    /// to pass.</summary>
    /// <param name="options">The runner's other arguments.</param>
    public static async Task RunAsync(Type probe, IReadOnlyDictionary<string, string> environment,
                                      params string[] options)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in new[] { "-class", probe.FullName!, "-noColor" }) start.ArgumentList.Add(a);
        foreach (string a in options) start.ArgumentList.Add(a);
        foreach (KeyValuePair<string, string> v in environment) start.Environment[v.Key] = v.Value;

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
        // And it ran the probe: a filter that matched nothing would also exit quietly.
        Assert.True(Regex.IsMatch(text, "Total: 1, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0"), text);
    }
}
