using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TmDq.App.Models.Processing;
using TmDq.App.Models.Settings;
using TmDq.App.Models.Streams;
using TmDq.App.ViewModels.Dialogs;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;

namespace TmDq.App.Tests;

/// <summary>
/// A stream's setup dialog without a window (plan step 4.1b): what it opens with in each mode, the problems that
/// stop OK as they arise (US7.0), OK and Cancel, and its Load and Save buttons through the core, with the folders
/// the file dialogs start in.
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class StreamSetupViewModelTests : IDisposable
{
    private readonly string _dir = TempFiles.NewPath("setupvm");

    public StreamSetupViewModelTests()
    {
        NativeCore.EnsureLoaded();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => TempFiles.DeleteDirectory(_dir, recursive: true);

    private static StreamSetup Row(StreamMode mode = StreamMode.FrameSyncLock) =>
        new()
        {
            PcmChannelId = 13, Label = "CH-01 PRN 15 5M", Mode = mode, SettingsMode = mode, Process = true,
            TmatsDataRateMbps = 5
        };

    private static StreamSetupViewModel Dialog(StreamSetup s, FakeFilePicker? files = null, string? appRoot = null,
                                               DialogFolders? folders = null) =>
        new(s, files ?? new FakeFilePicker(), appRoot, folders);

    /// <summary>Folders where a frame-sync file and a receiver-parameters file were last loaded or saved.</summary>
    private static DialogFolders Kept(string? frameSync, string? receiverParams)
    {
        var folders = new DialogFolders();
        if (frameSync is not null) folders.Remember(FileDialog.FrameSyncFile, frameSync);
        if (receiverParams is not null) folders.Remember(FileDialog.ReceiverParamsFile, receiverParams);
        return folders;
    }

    private static (string? FrameSync, string? ReceiverParams) FoldersOf(StreamSetupViewModel vm) =>
        (vm.Folders.FolderFor(FileDialog.FrameSyncFile), vm.Folders.FolderFor(FileDialog.ReceiverParamsFile));

    [Fact]
    public void TheDialogOpensWithTheRowAndIsNamedForItsMode()
    {
        StreamSetup s = Row() with { SyncPattern = "A345CA5C", SyncMask = "FFFF0000", BitsInMinorFrame = 1600,
                                     DataRateMbps = 2.5, SamplePeriod = SamplePeriod.TenMilliseconds,
                                     Randomized = true, Inverted = true };
        StreamSetupViewModel vm = Dialog(s);
        Assert.Equal(("A345CA5C", "FFFF0000", 1600, 2.5, 2, true, true),
                     (vm.SyncPattern, vm.SyncMask, vm.BitsInMinorFrame, vm.DataRateMbps, vm.PeriodIndex,
                      vm.Randomized, vm.Inverted));
        Assert.Equal("Configure Frame Sync Lock Rate \u2014 CH-01 PRN 15 5M", vm.Title);
        Assert.Equal("Apply to all Frame Sync Lock Rate streams", vm.ApplyToAllText);
        Assert.False(vm.ApplyToAll);   // off until asked for, as in v2.14.2's dialog
        Assert.False(vm.IsReceiverSnr);
        Assert.Equal("e.g. A345CA5C", vm.SyncPlaceholder);
        Assert.True(vm.CanAccept);
        Assert.Equal(s, vm.ToSetup());

        StreamSetupViewModel snr = Dialog(Row(StreamMode.ReceiverChannelInfo) with
        {
            PolarityIndex = 1, SlopeIndex = 2, ScaleDdBPerV = 41.5, NumReceivers = 7, ReceiverChannels = 5
        });
        Assert.Equal("Configure Receiver SNR \u2014 CH-01 PRN 15 5M", snr.Title);
        Assert.Equal("Apply to all Receiver SNR streams", snr.ApplyToAllText);
        Assert.Equal("Copy these settings to every other selected stream currently set to Receiver SNR mode.",
                     snr.ApplyToAllTip);
        Assert.True(snr.IsReceiverSnr);
        Assert.Equal("e.g. FE6B2840", snr.SyncPlaceholder);
        Assert.Equal((1, 2, 41.5, 7, 5),
                     (snr.PolarityIndex, snr.SlopeIndex, snr.ScaleDdBPerV, snr.NumReceivers, snr.ReceiverChannels));
        Assert.Equal(("41.500", "7", "5"), (snr.ScaleText, snr.NumReceiversText, snr.ReceiverChannelsText));
        Assert.Equal("(default word map)", snr.ReceiverParamsName);
    }

    [Fact]
    public void TheChoicesAreUs21sAndUs30sInTheirOrder()
    {
        // US2.1's voltage ranges and polarity, and US3.0's and US3.2's sample windows: the lists themselves, as
        // v2.14.2's dialog offered them. What each index means to the core is pinned natively
        // ("Constants: uiSamplePeriods", "Constants: uiSlopeVoltageBounds", "Constants: uiPolarityConstants").
        Assert.Equal(new[] { "1 s", "100 ms", "10 ms" }, StreamSetupViewModel.Periods);
        Assert.Equal(new[] { "Positive", "Negative" }, StreamSetupViewModel.Polarities);
        Assert.Equal(new[] { "±10 V", "±5 V", "0–10 V", "0–5 V" }, StreamSetupViewModel.Slopes);
    }

    [Fact]
    public void ADataRateOfZeroSaysWhatItMeans()
    {
        Assert.Equal("0 = TMATS (5.000 Mbps)", Dialog(Row()).DataRateHint);
        Assert.Equal("0 = TMATS", Dialog(Row() with { TmatsDataRateMbps = 0 }).DataRateHint);
    }

    [Fact]
    public void TheProblemsFollowTheFieldsAndHoldOk()
    {
        StreamSetupViewModel vm = Dialog(Row());
        vm.SyncPattern = "";
        Assert.Equal(new[] { StreamRules.PatternRequired }, vm.Problems);
        Assert.False(vm.CanAccept);
        Assert.False(vm.OkCommand.CanExecute(null));
        Assert.Equal(StreamRules.PatternRequired, vm.ProblemText);

        vm.SyncPattern = "fe6b28g0";
        Assert.Equal(new[] { "The frame sync pattern must be 1 to 16 hexadecimal digits." }, vm.Problems);
        vm.SyncPattern = "fe6b2840";
        Assert.True(vm.CanAccept);
        Assert.True(vm.OkCommand.CanExecute(null));

        vm.BitsPerFrameText = "";
        vm.DataRateText = "  ";
        Assert.Equal(new[] { "Bits Per Frame is empty.", "Data Rate is empty." }, vm.Problems);
        vm.BitsPerFrameText = "800";
        vm.DataRateText = "0";
        Assert.Empty(vm.Problems);
    }

    [Fact]
    public void TheReceiverFieldsAreCheckedOnlyForReceiverSnr()
    {
        StreamSetupViewModel lockDialog = Dialog(Row());
        lockDialog.ScaleText = "";
        lockDialog.NumReceiversText = "0";
        Assert.Empty(lockDialog.Problems);

        StreamSetupViewModel snr = Dialog(Row(StreamMode.ReceiverChannelInfo));
        snr.ScaleText = "";
        snr.NumReceiversText = "";
        snr.ReceiverChannelsText = "";
        Assert.Equal(new[] { "Scale (dB/V) is empty.", "Num Rcvrs is empty.", "Num Channels is empty." }, snr.Problems);
        snr.ScaleText = "20";
        snr.NumReceiversText = "101";
        snr.ReceiverChannelsText = "3";
        Assert.Equal(new[] { "Num Rcvrs must be from 1 to 100." }, snr.Problems);
    }

    [Theory]
    [InlineData("800", true)]
    [InlineData(" 800 ", true)]
    [InlineData("+800", true)]
    [InlineData("1e3", false)]
    [InlineData("800.5", false)]
    [InlineData("800.0", false)]
    [InlineData("8 00", false)]
    [InlineData("8,000", false)]
    [InlineData("abc", false)]
    [InlineData("0x40", false)]
    [InlineData("99999999999999999999999", false)]
    public void BitsPerFrameMustBeAnInteger(string text, bool whole)
    {
        StreamSetupViewModel vm = Dialog(Row());
        vm.BitsPerFrameText = text;
        if (whole)
            Assert.DoesNotContain("Bits Per Frame must be a whole number.", vm.Problems);
        else
        {
            Assert.Equal(new[] { "Bits Per Frame must be a whole number." }, vm.Problems);
            Assert.Null(vm.BitsInMinorFrame);
            Assert.False(vm.CanAccept);
            Assert.False(vm.OkCommand.CanExecute(null));
            Assert.Equal(Row().BitsInMinorFrame, vm.ToSetup().BitsInMinorFrame);   // the row keeps what it opened with
        }
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("5", true)]
    [InlineData("5.", true)]
    [InlineData(".5", true)]
    [InlineData("2.500", true)]
    [InlineData("1e1", true)]
    [InlineData("-0", true)]
    [InlineData("5,0", false)]
    [InlineData("5 Mbps", false)]
    [InlineData("NaN", false)]
    [InlineData("Infinity", false)]
    [InlineData("-", false)]
    [InlineData("1.2.3", false)]
    public void DataRateMustBeANumber(string text, bool number)
    {
        StreamSetupViewModel vm = Dialog(Row());
        vm.DataRateText = text;
        if (number)
        {
            Assert.DoesNotContain("Data Rate must be a number.", vm.Problems);
            Assert.NotNull(vm.DataRateMbps);
        }
        else
        {
            Assert.Equal(new[] { "Data Rate must be a number." }, vm.Problems);
            Assert.Null(vm.DataRateMbps);
            Assert.False(vm.CanAccept);
        }
    }

    [Fact]
    public void ADataRateOfZeroStillMeansTmatsAndALimitIsStillALimit()
    {
        StreamSetupViewModel vm = Dialog(Row());
        vm.DataRateText = "0";
        Assert.True(vm.CanAccept);
        Assert.Equal(0.0, vm.ToSetup().DataRateMbps);
        vm.DataRateText = "1000.5";
        Assert.Equal(new[] { "Data Rate must be from 0 (the TMATS rate) to 1000 Mbps." }, vm.Problems);
        vm.DataRateText = "-1";
        Assert.Equal(new[] { "Data Rate must be from 0 (the TMATS rate) to 1000 Mbps." }, vm.Problems);
        vm.BitsPerFrameText = "63";
        Assert.Contains("Bits Per Frame must be from 64 to 65536.", vm.Problems);
        vm.BitsPerFrameText = "99999999999";   // past an int: the nearest one, which is out of range
        Assert.Contains("Bits Per Frame must be from 64 to 65536.", vm.Problems);
        vm.DataRateText = "0";
        vm.BitsPerFrameText = "4294968096";   // 2^32 + 800: an int that wrapped would be a valid 800
        Assert.Equal(new[] { "Bits Per Frame must be from 64 to 65536." }, vm.Problems);
        vm.BitsPerFrameText = null!;   // a box that reports no text is an empty one
        Assert.Equal(new[] { "Bits Per Frame is empty." }, vm.Problems);
    }

    [Fact]
    public void TheReceiverFieldsAreRefusedAsTheyAreTyped()
    {
        StreamSetupViewModel snr = Dialog(Row(StreamMode.ReceiverChannelInfo));
        snr.ScaleText = "twenty";
        snr.NumReceiversText = "2.5";
        snr.ReceiverChannelsText = "3x";
        Assert.Equal(new[]
        {
            "Scale (dB/V) must be a number.", "Num Rcvrs must be a whole number.",
            "Num Channels must be a whole number."
        }, snr.Problems);
        Assert.False(snr.CanAccept);
        snr.ScaleText = "12.5";
        snr.NumReceiversText = "4";
        snr.ReceiverChannelsText = "3";
        Assert.Empty(snr.Problems);
        snr.ScaleText = "0";
        Assert.Equal(new[] { "Scale (dB/V) must be from 0.001 to 999.999." }, snr.Problems);

        // The lock dialog does not check what it does not show.
        StreamSetupViewModel lockDialog = Dialog(Row());
        lockDialog.ScaleText = "twenty";
        lockDialog.NumReceiversText = "2.5";
        Assert.Empty(lockDialog.Problems);
    }

    [Fact]
    public void ANumberIsShownWithoutLosingAnyOfIt()
    {
        // Three decimals as the spin boxes showed them, unless that would change the value now that the text is what
        // is held.
        StreamSetupViewModel vm = Dialog(Row() with { DataRateMbps = 0.0005 });
        Assert.Equal("0.0005", vm.DataRateText);
        Assert.Equal(0.0005, vm.ToSetup().DataRateMbps);
        Assert.Equal("5.000", Dialog(Row() with { DataRateMbps = 5 }).DataRateText);
        Assert.Equal("32767", Dialog(Row() with { BitsInMinorFrame = 32767 }).BitsPerFrameText);
    }

    [Fact]
    public void TypingANumberTellsEveryoneWhoReadsTheProblems()
    {
        StreamSetupViewModel vm = Dialog(Row());
        var said = new System.Collections.Generic.List<string?>();
        vm.PropertyChanged += (_, e) => said.Add(e.PropertyName);
        vm.BitsPerFrameText = "x";
        Assert.Contains(nameof(StreamSetupViewModel.BitsPerFrameText), said);
        Assert.Contains(nameof(StreamSetupViewModel.ProblemText), said);
        Assert.Contains(nameof(StreamSetupViewModel.CanAccept), said);
    }

    [Fact]
    public void OkAcceptsAndCancelDoesNot()
    {
        StreamSetupViewModel vm = Dialog(Row());
        int closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        vm.SyncPattern = "";
        vm.OkCommand.Execute(null);
        Assert.Equal((0, false), (closed, vm.Accepted));
        vm.CancelCommand.Execute(null);
        Assert.Equal((1, false), (closed, vm.Accepted));

        StreamSetupViewModel ok = Dialog(Row());
        ok.CloseRequested += (_, _) => closed++;
        ok.OkCommand.Execute(null);
        Assert.Equal((2, true), (closed, ok.Accepted));
    }

    [Fact]
    public void WhatTheDialogHoldsIsTheSetupItGivesBack()
    {
        StreamSetupViewModel vm = Dialog(Row(StreamMode.ReceiverChannelInfo));
        vm.SyncPattern = "FE6B2840";
        vm.SyncMask = "FFFF0000";
        vm.BitsPerFrameText = "800";
        vm.DataRateText = "0.8";
        vm.PeriodIndex = 1;
        vm.Randomized = true;
        vm.Inverted = true;
        vm.PolarityIndex = 1;
        vm.SlopeIndex = 0;
        vm.ScaleText = "12.5";
        vm.NumReceiversText = "12";
        vm.ReceiverChannelsText = "4";
        Assert.Equal(Row(StreamMode.ReceiverChannelInfo) with
        {
            SyncPattern = "FE6B2840", SyncMask = "FFFF0000", BitsInMinorFrame = 800, DataRateMbps = 0.8,
            SamplePeriod = SamplePeriod.HundredMilliseconds, Randomized = true, Inverted = true,
            PolarityIndex = 1, SlopeIndex = 0, ScaleDdBPerV = 12.5, NumReceivers = 12, ReceiverChannels = 4,
        }, vm.ToSetup());
    }

    // --- Load and Save ---

    private string AppRootWithSettings(params string[] subfolders)
    {
        string root = Path.Combine(_dir, "app");
        foreach (string sub in subfolders) Directory.CreateDirectory(Path.Combine(root, "settings", sub));
        return root;
    }

    [Fact]
    public async Task LoadStartsInTheShippedFolderUntilEachKindHasItsOwnAndSaveInItsOwn()
    {
        // Nothing loaded or saved yet: each Load in its shipped folder, each Save the platform's choice.
        string root = AppRootWithSettings(StreamFiles.FrameSyncFolder, StreamFiles.ReceiverParamsFolder);
        var files = new FakeFilePicker();
        StreamSetupViewModel vm = Dialog(Row(StreamMode.ReceiverChannelInfo), files, root);
        await vm.LoadFrameSyncCommand.ExecuteAsync(null);
        await vm.SaveFrameSyncCommand.ExecuteAsync(null);
        await vm.LoadReceiverParamsCommand.ExecuteAsync(null);
        await vm.SaveReceiverParamsCommand.ExecuteAsync(null);
        Assert.Equal(new[]
        {
            ("open", "Load Frame Sync Parameters", (string?)Path.Combine(root, "settings", "framesync_patterns")),
            ("save", "Save Frame Sync Parameters", (string?)null),
            ("open", "Load Receiver Parameters", (string?)Path.Combine(root, "settings", "receiver_params")),
            ("save", "Save Receiver Parameters", (string?)null),
        }, files.Asked);
        Assert.Equal("", vm.FileMessage);   // every dialog was canceled: nothing happened
        Assert.Equal(((string?)null, (string?)null), FoldersOf(vm));   // and nothing is remembered

        // Each kind loaded or saved before: its Load and its Save start there, the shipped folder no longer.
        files = new FakeFilePicker();
        vm = Dialog(Row(StreamMode.ReceiverChannelInfo), files, root, Kept(@"C:\sync", @"C:\receivers"));
        await vm.LoadFrameSyncCommand.ExecuteAsync(null);
        await vm.SaveFrameSyncCommand.ExecuteAsync(null);
        await vm.LoadReceiverParamsCommand.ExecuteAsync(null);
        await vm.SaveReceiverParamsCommand.ExecuteAsync(null);
        Assert.Equal(new[] { @"C:\sync", @"C:\sync", @"C:\receivers", @"C:\receivers" },
                     files.Asked.Select(a => a.Folder));
        Assert.Equal(((string?)@"C:\sync", (string?)@"C:\receivers"), FoldersOf(vm));
    }

    [Fact]
    public async Task WithoutTheShippedFolderLoadStartsInItsOwnOrThePlatformsChoice()
    {
        var files = new FakeFilePicker();
        StreamSetupViewModel vm = Dialog(Row(), files, AppRootWithSettings(), Kept(@"C:\last", null));
        await vm.LoadFrameSyncCommand.ExecuteAsync(null);
        await vm.LoadReceiverParamsCommand.ExecuteAsync(null);
        Assert.Equal(new[] { @"C:\last", null }, files.Asked.Select(a => a.Folder));
        Assert.Equal(@"C:\last", StreamFiles.LoadFolder(null, StreamFiles.FrameSyncFolder, @"C:\last"));
        string root = AppRootWithSettings(StreamFiles.FrameSyncFolder);
        Assert.Equal(@"C:\last", StreamFiles.LoadFolder(root, StreamFiles.FrameSyncFolder, @"C:\last"));
        Assert.Equal(Path.Combine(root, "settings", "framesync_patterns"),
                     StreamFiles.LoadFolder(root, StreamFiles.FrameSyncFolder, null));
        Assert.Null(StreamFiles.LoadFolder(root, StreamFiles.ReceiverParamsFolder, null));
    }

    [Fact]
    public async Task LoadingAPatternFileShowsItAndRemembersTheFolder()
    {
        string prn11 = Repo.Prn11Toml;
        FrameSyncFileData file = FrameSyncFile.Read(prn11);
        StreamSetupViewModel vm = Dialog(Row() with { DataRateMbps = 3 }, new FakeFilePicker(prn11));
        await vm.LoadFrameSyncCommand.ExecuteAsync(null);
        Assert.Equal((file.Pattern.ToUpperInvariant(), (int?)file.BitsPerFrame), (vm.SyncPattern, vm.BitsInMinorFrame));
        Assert.Equal(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{file.BitsPerFrame}"),
                     vm.BitsPerFrameText);
        Assert.Equal(3.0, vm.DataRateMbps);   // a per-session field: not in the file, left alone
        Assert.Equal("Loaded framesync_PRN11.toml.", vm.FileMessage);
        // Frame-sync files start there from now on; receiver parameters keep their own.
        Assert.Equal(((string?)Path.GetDirectoryName(prn11), (string?)null), FoldersOf(vm));
        Assert.True(vm.CanAccept);
    }

    [Fact]
    public async Task AFileThatChangesNothingSaysSoAndNotThatItWasLoaded()
    {
        string prn11 = Repo.Prn11Toml;
        string empty = Path.Combine(_dir, "empty.toml");
        File.WriteAllText(empty, "# says nothing\n");
        StreamSetupViewModel vm = Dialog(Row() with { Inverted = false }, new FakeFilePicker(empty, prn11, prn11));

        await vm.LoadFrameSyncCommand.ExecuteAsync(null);
        Assert.Equal("Nothing changed: empty.toml holds no setting that differs from these.", vm.FileMessage);

        await vm.LoadFrameSyncCommand.ExecuteAsync(null);
        Assert.Equal("Loaded framesync_PRN11.toml.", vm.FileMessage);
        await vm.LoadFrameSyncCommand.ExecuteAsync(null);   // the same file again: it is what is shown now
        Assert.Equal("Nothing changed: framesync_PRN11.toml holds no setting that differs from these.", vm.FileMessage);
    }

    [Fact]
    public async Task AFileThatCannotBeReadSaysWhyAndChangesNothing()
    {
        // The core's readers take a file that will not open for one that says nothing. For a pattern file that
        // unchecked Invert Data under "Loaded"; for a receiver-parameters file it made the file the row's word map.
        string gone = Path.Combine(_dir, "gone.toml"), held = Path.Combine(_dir, "held.toml");
        File.Copy(Repo.RasaToml, held);
        StreamSetup shown = Row(StreamMode.ReceiverChannelInfo) with { Inverted = true };
        StreamSetupViewModel vm = Dialog(shown, new FakeFilePicker(gone, gone, held));

        await vm.LoadFrameSyncCommand.ExecuteAsync(null);
        Assert.Equal("Could not load gone.toml: the file is not there.", vm.FileMessage);
        Assert.True(vm.Inverted);

        await vm.LoadReceiverParamsCommand.ExecuteAsync(null);
        Assert.Equal("Could not load gone.toml: the file is not there.", vm.FileMessage);

        // A file another program holds: the system's reason, and the file that could be read a moment later is not
        // taken for one that says nothing.
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await vm.LoadReceiverParamsCommand.ExecuteAsync(null);
        }
        Assert.StartsWith("Could not load held.toml: ", vm.FileMessage);
        Assert.Contains("being used by another process", vm.FileMessage);

        Assert.Equal(shown, vm.ToSetup());   // nothing on the dialog moved, the word map included
        Assert.Equal(((string?)null, (string?)null), FoldersOf(vm));   // and no folder is remembered for a file unread
    }

    [Fact]
    public async Task SavingAPatternFileWritesWhatIsShown()
    {
        string target = Path.Combine(_dir, "mine");
        StreamSetupViewModel vm = Dialog(Row(), new FakeFilePicker(target));
        vm.SyncPattern = "fe6b2840";
        vm.BitsPerFrameText = "800";
        vm.Inverted = true;
        await vm.SaveFrameSyncCommand.ExecuteAsync(null);
        FrameSyncFileData written = FrameSyncFile.Read(target + ".toml");
        Assert.Equal(("FE6B2840", (int?)800, true), (written.Pattern, written.BitsPerFrame, written.Inverted));
        Assert.Equal("Saved mine.toml.", vm.FileMessage);
        Assert.Equal(((string?)_dir, (string?)null), FoldersOf(vm));
    }

    [Fact]
    public async Task ASaveThatFailsSaysSo()
    {
        string blocked = Path.Combine(_dir, "no-such-folder", "x.toml");
        StreamSetupViewModel vm = Dialog(Row(StreamMode.ReceiverChannelInfo), new FakeFilePicker(blocked, blocked),
                                         folders: Kept(@"C:\sync", @"C:\receivers"));
        await vm.SaveFrameSyncCommand.ExecuteAsync(null);
        Assert.StartsWith("Could not save: ", vm.FileMessage);
        await vm.SaveReceiverParamsCommand.ExecuteAsync(null);
        Assert.StartsWith("Could not save: ", vm.FileMessage);
        Assert.Contains("x.toml", vm.FileMessage, StringComparison.Ordinal);
        // Nothing was written: neither folder moves.
        Assert.Equal(((string?)@"C:\sync", (string?)@"C:\receivers"), FoldersOf(vm));
    }

    [Fact]
    public async Task LoadingReceiverParametersShowsThemAndTheWordMap()
    {
        string rasa = Repo.RasaToml;
        // Every field shown starts away from what RASA says, so each one the load does not reach stays visibly wrong.
        StreamSetup shown = Row(StreamMode.ReceiverChannelInfo) with
        {
            BitsInMinorFrame = 800, PolarityIndex = 0, SlopeIndex = 0, ScaleDdBPerV = 1, NumReceivers = 1,
            ReceiverChannels = 5
        };
        StreamSetupViewModel vm = Dialog(shown, new FakeFilePicker(rasa));
        await vm.LoadReceiverParamsCommand.ExecuteAsync(null);
        ReceiverParams expected = ReceiverParamsFile.Read(rasa, StreamFiles.ReceiverParamsOf(shown));
        Assert.NotEqual(StreamFiles.ReceiverParamsOf(shown), expected);
        Assert.Equal((expected.PolarityIndex, expected.SlopeIndex, expected.ScaleDdBPerV, expected.NumReceivers,
                      expected.ReceiverChannels),
                     (vm.PolarityIndex, vm.SlopeIndex, vm.ScaleDdBPerV, vm.NumReceivers, vm.ReceiverChannels));
        Assert.Equal(3, vm.ReceiverChannels);
        Assert.Equal("3", vm.ReceiverChannelsText);
        Assert.Equal("RASA.toml", vm.ReceiverParamsName);
        Assert.Equal(rasa, vm.ToSetup().ReceiverParamsToml);
        Assert.Equal("Loaded RASA.toml.", vm.FileMessage);
    }

    [Fact]
    public async Task SavingReceiverParametersWritesWhatIsShown()
    {
        string target = Path.Combine(_dir, "rx.toml");
        StreamSetupViewModel vm = Dialog(Row(StreamMode.ReceiverChannelInfo) with { BitsInMinorFrame = 800 },
                                         new FakeFilePicker(target));
        vm.ScaleText = "12.5";
        vm.NumReceiversText = "4";
        await vm.SaveReceiverParamsCommand.ExecuteAsync(null);
        Assert.Equal(new ReceiverParams(0, 3, 12.5, 4, 3), ReceiverParamsFile.Read(target));
        Assert.Equal("Saved rx.toml.", vm.FileMessage);
        Assert.Equal(((string?)null, (string?)_dir), FoldersOf(vm));
        Assert.Equal("", vm.ToSetup().ReceiverParamsToml);   // saving does not change the row's word map
    }

    [Fact]
    public void WithoutAFilePickerLoadAndSaveAreUnavailable()
    {
        var vm = new StreamSetupViewModel(Row(), null, null, null);
        Assert.False(vm.LoadFrameSyncCommand.CanExecute(null));
        Assert.False(vm.SaveReceiverParamsCommand.CanExecute(null));
    }
}
