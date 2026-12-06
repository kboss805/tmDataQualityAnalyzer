using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// TempFiles, which every test here cleans up through: it must wait out another process holding a file for a moment
/// (what failed CI on PR #218: a passing test's cleanup met the runner's virus scanner), and must still fail when a
/// file stays held, because some tests delete a file to prove the library released it.
/// </summary>
public class TempFilesTests
{
    private static string NewPath(string suffix = ".tmp") =>
        TempFiles.NewPath("tempfiles", suffix);

    /// <summary>Holds a file open with no sharing at all, as a scanner can, and lets go after the delay, on a thread of
    /// its own. Not a thread-pool task: on a two-core CI runner with the suite running in parallel, a task waited
    /// longer than the whole window for a pool thread, so the file was never released in time (CI on PR
    /// #221).</summary>
    private static Thread HoldFor(string path, TimeSpan delay)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = new Thread(() =>
        {
            try { Thread.Sleep(delay); }
            finally { stream.Dispose(); }
        }) { IsBackground = true, Name = "TempFilesTests hold" };
        release.Start();
        return release;
    }

    [Fact]
    public void ANewPathIsUniqueUnderTheTempFolderAndNothingIsCreatedThere()
    {
        string a = TempFiles.NewPath("probe", ".csv"), b = TempFiles.NewPath("probe", ".csv"),
               folder = TempFiles.NewPath("probe");
        Assert.NotEqual(a, b);
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()),
                     Path.GetFullPath(Path.GetDirectoryName(a)!) + Path.DirectorySeparatorChar);
        Assert.StartsWith("tmdq-probe-", Path.GetFileName(a), StringComparison.Ordinal);
        Assert.EndsWith(".csv", a, StringComparison.Ordinal);
        Assert.DoesNotContain('.', Path.GetFileName(folder));
        Assert.False(File.Exists(a) || Directory.Exists(folder));
    }

    [Fact]
    public void AFileHeldForAMomentIsDeletedOnceItIsReleased()
    {
        // Through the public call and its own window: a brief hold must not fail a cleanup.
        string path = NewPath();
        File.WriteAllText(path, "x");
        // The clock starts before the hold: the hold ends 400 ms after its thread starts, so a stall between the two
        // cannot make a correct wait measure short (it read 194 ms on a busy CI runner when the clock started second).
        Stopwatch clock = Stopwatch.StartNew();
        Thread release = HoldFor(path, TimeSpan.FromMilliseconds(400));
        TempFiles.Delete(path);
        Assert.False(File.Exists(path));
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(300),
                    $"it did not wait for the release ({clock.ElapsedMilliseconds} ms)");
        Assert.True(release.Join(TimeSpan.FromSeconds(10)), "the holding thread did not finish");
    }

    [Fact]
    public void AFileStillHeldWhenTheWindowEndsIsAnError()
    {
        // A leaked handle never lets go: the delete must give up and say so, after trying for the whole window.
        string path = NewPath();
        File.WriteAllText(path, "x");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Stopwatch clock = Stopwatch.StartNew();
            Assert.Throws<IOException>(() => TempFiles.Delete(path, TimeSpan.FromMilliseconds(300)));
            Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(300),
                        $"it gave up early ({clock.ElapsedMilliseconds} ms)");
            Assert.True(File.Exists(path));
        }
        TempFiles.Delete(path);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void AFileHeldForAMomentIsReadOnceItIsReleased()
    {
        // What failed CI on PRs #244 and #245: a CSV read back the instant the core had written it, met the scanner.
        string path = NewPath();
        File.WriteAllText(path, "written");
        try
        {
            // The clock starts before the hold, as above.
            Stopwatch clock = Stopwatch.StartNew();
            Thread release = HoldFor(path, TimeSpan.FromMilliseconds(400));
            Assert.Equal("written", TempFiles.ReadAllText(path));
            Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(300),
                        $"it did not wait for the release ({clock.ElapsedMilliseconds} ms)");
            Assert.True(release.Join(TimeSpan.FromSeconds(10)), "the holding thread did not finish");

            release = HoldFor(path, TimeSpan.FromMilliseconds(400));
            Assert.Equal("written"u8.ToArray(), TempFiles.ReadAllBytes(path));
            Assert.True(release.Join(TimeSpan.FromSeconds(10)), "the holding thread did not finish");
        }
        finally
        {
            TempFiles.Delete(path);
        }
    }

    [Fact]
    public void AFileStillHeldWhenTheWindowEndsIsNotRead()
    {
        // A leaked handle never lets go: the read gives up and says so, after trying for the whole window.
        string path = NewPath();
        File.WriteAllText(path, "x");
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Stopwatch clock = Stopwatch.StartNew();
                Assert.Throws<IOException>(() => TempFiles.ReadAllBytes(path, TimeSpan.FromMilliseconds(300)));
                Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(300),
                            $"it gave up early ({clock.ElapsedMilliseconds} ms)");
            }
        }
        finally
        {
            TempFiles.Delete(path);
        }
    }

    [Fact]
    public void AMissingFileIsNotReadAndIsNotWaitedFor()
    {
        // As File.ReadAllBytes: a file that is not there will not appear, so it is an error at once.
        Stopwatch clock = Stopwatch.StartNew();
        Assert.Throws<FileNotFoundException>(() => TempFiles.ReadAllBytes(NewPath()));
        Assert.Throws<FileNotFoundException>(() => TempFiles.ReadAllText(NewPath()));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1),
                    $"a missing file was retried ({clock.ElapsedMilliseconds} ms)");
    }

    [Fact]
    public void TheDefaultWindowIsLongEnoughForAScanAndShortEnoughToFailALeak()
    {
        Assert.InRange(TempFiles.Window, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void AMissingFileIsNotAnErrorAndIsNotWaitedFor()
    {
        // As File.Delete: nothing there, nothing to do.
        Stopwatch clock = Stopwatch.StartNew();
        TempFiles.Delete(NewPath());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void ATryDeleteOfAFolderHeldBeyondTheWindowGivesUpQuietlyAndOneNotThereIsGone()
    {
        // The scratch folders of the build-tool tests: a child process may still hold a file, and that is no failure.
        string dir = NewPath("");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "held.bin");
        File.WriteAllText(file, "x");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(TempFiles.TryDeleteDirectory(dir, TimeSpan.FromMilliseconds(200)));
            Assert.True(Directory.Exists(dir));
        }
        Assert.True(TempFiles.TryDeleteDirectory(dir));
        Assert.False(Directory.Exists(dir));
        Assert.True(TempFiles.TryDeleteDirectory(dir));   // already gone
    }

    [Fact]
    public void AMissingFolderIsAnErrorAtOnce()
    {
        // As Directory.Delete, and not retried: a folder that is not there will not appear.
        Stopwatch clock = Stopwatch.StartNew();
        Assert.Throws<DirectoryNotFoundException>(() => TempFiles.DeleteDirectory(NewPath(""), recursive: true));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1),
                    $"a missing folder was retried ({clock.ElapsedMilliseconds} ms)");
    }

    [Fact]
    public void AFolderWithAFileHeldForAMomentIsDeletedOnceItIsReleased()
    {
        string dir = NewPath("");
        Directory.CreateDirectory(Path.Combine(dir, "inner"));
        string file = Path.Combine(dir, "inner", "held.bin");
        File.WriteAllText(file, "x");
        Thread release = HoldFor(file, TimeSpan.FromMilliseconds(400));
        TempFiles.DeleteDirectory(dir, recursive: true);
        Assert.False(Directory.Exists(dir));
        Assert.True(release.Join(TimeSpan.FromSeconds(10)), "the holding thread did not finish");
    }

    [Fact]
    public void AnEmptyFolderIsDeletedWithoutRecursion()
    {
        string dir = NewPath("");
        Directory.CreateDirectory(dir);
        TempFiles.DeleteDirectory(dir);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void ANonEmptyFolderWithoutRecursionIsStillAnError()
    {
        // Some cleanups delete without recursion on purpose, so a file the test forgot to remove is noticed.
        string dir = NewPath("");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "left-behind.txt"), "x");
        try
        {
            Assert.Throws<IOException>(
                () => TempFiles.DeleteDirectory(dir, recursive: false, TimeSpan.FromMilliseconds(200)));
            Assert.True(Directory.Exists(dir));
        }
        finally
        {
            TempFiles.DeleteDirectory(dir, recursive: true);
        }
    }

    [Fact]
    public void AnAccessDenialThatDoesNotClearIsAnError()
    {
        // A read-only file is refused with UnauthorizedAccessException, which is retried (Windows also uses it
        // for a file another process has marked for deletion) and then reported, not swallowed.
        string path = NewPath();
        File.WriteAllText(path, "x");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            Stopwatch clock = Stopwatch.StartNew();
            Assert.Throws<UnauthorizedAccessException>(() => TempFiles.Delete(path, TimeSpan.FromMilliseconds(200)));
            Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(200),
                        $"an access denial was not retried ({clock.ElapsedMilliseconds} ms)");
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            TempFiles.Delete(path);
        }
    }
}
