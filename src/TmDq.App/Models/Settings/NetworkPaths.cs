using System;
using System.IO;

namespace TmDq.App.Models.Settings;

/// <summary>Which paths are on another machine. Opening one, or only asking whether it exists, has Windows sign in to
/// that machine as the user, and waits when it cannot be reached.</summary>
public static class NetworkPaths
{
    /// <summary>Whether <paramref name="path"/> names a machine itself (<c>\\server\share\x</c>, in either slash and
    /// behind a <c>\\?\</c> or <c>\??\</c> prefix too), as against a drive letter, which the user mapped.</summary>
    public static bool IsShare(string path)
    {
        string p = path.Trim().Replace('/', '\\');
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = @"\\?\" + p[4..];
        if (!p.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        // \\?\C:\x and \\.\C:\x are this machine's drives; every other form is taken for a share.
        bool prefixed = p.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                        p.StartsWith(@"\\.\", StringComparison.Ordinal);
        return !(prefixed && p.Length >= 6 && char.IsAsciiLetter(p[4]) && p[5] == ':');
    }

    /// <summary>Whether <paramref name="path"/> is on a share or on a drive letter mapped to one. Asks Windows only
    /// what kind of drive the letter is, which does not reach the other machine.</summary>
    public static bool IsRemote(string path)
    {
        if (IsShare(path)) return true;
        try
        {
            return Path.GetPathRoot(path) is { Length: > 0 } root && char.IsAsciiLetter(root[0]) &&
                   new DriveInfo(root[..1]).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
