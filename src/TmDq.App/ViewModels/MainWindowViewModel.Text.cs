using System;
using System.Collections.Generic;
using System.Globalization;
using TmDq.App.Models.Processing;

namespace TmDq.App.ViewModels;

// The words made from a run and its files: sizes, counts, names and the status line.
public sealed partial class MainWindowViewModel
{
    /// <summary>A file size as v2.14.2's log gave it: megabytes from 1 MiB, kilobytes below, one decimal.</summary>
    public static string SizeText(long bytes) => bytes >= 1048576
        ? (bytes / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) + " MB"
        : (bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " KB";

    /// <summary>A channel count as v2.14.2's log gave it: "none" for zero.</summary>
    public static string CountText(int count) => count == 0 ? "none" : count.ToString(CultureInfo.InvariantCulture);

    /// <summary>A file name as the plot's title, Plot File, a template's name and a batch's per-file exports take it,
    /// as v2.x took it: up to its first dot (all of it without one).</summary>
    public static string BaseName(string fileName)
    {
        int dot = fileName.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? fileName : fileName[..dot];
    }

    /// <summary><paramref name="name"/> if <paramref name="taken"/> does not hold it (by the set's own comparison),
    /// else the first of "name (2)", "name (3)"... that it does not.</summary>
    internal static string UniqueName(string name, IReadOnlySet<string> taken)
    {
        if (!taken.Contains(name)) return name;
        for (int i = 2; ; i++)
        {
            string candidate = string.Create(CultureInfo.InvariantCulture, $"{name} ({i})");
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    /// <summary>The status line after a run: that it finished and how many streams it processed, and how many it could
    /// not (the log says which, and why). The numbers of each stream are in the log and on the plot, not
    /// here.</summary>
    public static string Describe(string name, RunOutcome outcome)
    {
        int done = outcome.Streams.Count, failed = outcome.Errors.Count;
        string text = string.Create(CultureInfo.InvariantCulture,
            $"Finished processing {name}: {done} {(done == 1 ? "stream" : "streams")}");
        return failed == 0
            ? text + "."
            : string.Create(CultureInfo.InvariantCulture, $"{text}, {failed} not processed. See the log.");
    }
}
