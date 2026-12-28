namespace TmDq.App.Models.Export;

/// <summary>Whether a file the session exports was written, and when it was not, why: the reason the log gives after
/// the path, so that a file open in another program does not read as a full disk.</summary>
/// <param name="Error">Why the file was not written; null when it was.</param>
public readonly record struct WriteResult(string? Error)
{
    /// <summary>The file was written.</summary>
    public static WriteResult Written => new(null);

    public bool Ok => Error is null;

    /// <summary>What a log line that names the file ends with: nothing for a file written, " (the reason)" for one
    /// that was not, the reason without the full stop it may end with.</summary>
    public string Suffix => Error is null ? "" : " (" + Error.TrimEnd().TrimEnd('.') + ")";
}
