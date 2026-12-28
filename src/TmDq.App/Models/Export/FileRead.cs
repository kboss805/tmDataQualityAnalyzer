using System;
using System.IO;

namespace TmDq.App.Models.Export;

/// <summary>Whether a file the user chose can be read at all, asked before its reader is: the core's readers take a
/// file that will not open for one that says nothing, so without this a stale Recent Files entry or a file another
/// program holds reads as a CSV of the wrong layout, or as a settings file that changes nothing.</summary>
public static class FileRead
{
    /// <summary>Why <paramref name="path"/> cannot be read (it is not there, or another program holds it), or null if
    /// it can.</summary>
    public static string? UnreadableBecause(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return "the file is not there.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message.TrimEnd();
        }
    }
}
