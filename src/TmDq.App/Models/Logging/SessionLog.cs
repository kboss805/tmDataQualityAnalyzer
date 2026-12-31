using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TmDq.App.Models.Export;

namespace TmDq.App.Models.Logging;

/// <summary>How a log line is shown: its color in the sidebar.</summary>
public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>One line of the log: the clock time it was added and its text, which may span several lines.</summary>
public sealed record LogEntry(string Time, string Text, LogLevel Level)
{
    /// <summary>The line as the sidebar shows it, and as an export writes it.</summary>
    public string Line => Time + "  " + Text;
}

/// <summary>
/// The session's log, the sidebar's contents (US3.0 to US3.2 report through it). A line's level is given by whoever
/// knows it (an error from the core is an error whatever it says); a plain line is classified by its text
/// (<see cref="Classify"/>), as v2.x classified it. Used on the UI thread only.
/// </summary>
public sealed class SessionLog
{
    private readonly TimeProvider _clock;

    public SessionLog(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>Every line, oldest first.</summary>
    public ObservableCollection<LogEntry> Entries { get; } = new();

    /// <summary>The level a plain line's text implies, highest first: ERROR, then WARNING, then the two lines that
    /// report success, else information. Case matters, as it did in v2.x.</summary>
    public static LogLevel Classify(string message)
    {
        if (message.Contains("ERROR", StringComparison.Ordinal)) return LogLevel.Error;
        if (message.Contains("WARNING", StringComparison.Ordinal)) return LogLevel.Warning;
        if (message.StartsWith("Pre-scan result:", StringComparison.Ordinal) ||
            message.StartsWith("Processing complete", StringComparison.Ordinal))
            return LogLevel.Success;
        return LogLevel.Info;
    }

    /// <summary>Adds a line, classified by its text.</summary>
    public void Add(string message) => Add(message, Classify(message));

    public void Add(string message, LogLevel level) =>
        Entries.Add(new LogEntry(_clock.GetLocalNow().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                                 Printable(message), level));

    /// <summary><paramref name="message"/> as the log shows and exports it: its own line breaks as "\n", tabs kept, and
    /// every other control character, and every character that turns the direction of the text around, as U+FFFD. A
    /// line carries names from recordings and files, and one of these in a name would hide or reorder what the line
    /// says.</summary>
    public static string Printable(string message)
    {
        string text = message.Replace("\r\n", "\n", StringComparison.Ordinal);
        return text.Any(IsUnprintable)
            ? string.Create(text.Length, text, (to, from) =>
            {
                for (int i = 0; i < from.Length; i++) to[i] = IsUnprintable(from[i]) ? '\uFFFD' : from[i];
            })
            : text;
    }

    /// <summary><paramref name="text"/> as a sentence shows it inside itself: <see cref="Printable"/>, with a line
    /// break or a tab U+FFFD too. A path from a template is shown so where the user is asked to trust it.</summary>
    public static string PrintableLine(string text) =>
        Printable(text).Replace('\n', '\uFFFD').Replace('\t', '\uFFFD');

    private static bool IsUnprintable(char c) =>
        (char.IsControl(c) && c is not ('\n' or '\t')) || c is (>= '\u202A' and <= '\u202E')
                                                              or (>= '\u2066' and <= '\u2069');

    public void Error(string message) => Add(message, LogLevel.Error);

    public void Warning(string message) => Add(message, LogLevel.Warning);

    public void Success(string message) => Add(message, LogLevel.Success);

    /// <summary>The whole log as text, a line per entry (an entry's own line breaks kept).</summary>
    public string PlainText => string.Join("\n", Entries.Select(e => e.Line));

    /// <summary>Writes the log to <paramref name="path"/> as v2.14.2's export did (US6.2): each line as the sidebar
    /// shows it, CR LF line ends, UTF-8 without a byte-order mark, ending with a line end. Not written, with the
    /// reason, when the file cannot be written.</summary>
    public WriteResult WriteTo(string path)
    {
        string text = PlainText.Replace("\n", "\r\n", StringComparison.Ordinal);
        if (!text.EndsWith("\r\n", StringComparison.Ordinal)) text += "\r\n";
        try
        {
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return WriteResult.Written;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException)
        {
            return new WriteResult(e.Message);
        }
    }
}
