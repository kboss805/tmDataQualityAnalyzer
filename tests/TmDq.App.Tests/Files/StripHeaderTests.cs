using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TmDq.App.Models.Logging;
using TmDq.App.Models.Processing;
using TmDq.App.Platform;
using TmDq.App.Services;
using TmDq.App.ViewModels;
using TmDq.App.ViewModels.Dialogs;
using TmDq.App.Views.Dialogs;
using TmDq.Core;
using TmDq.Core.Tests;
using Xunit;
using static TmDq.App.Tests.Frames;

namespace TmDq.App.Tests;

/// <summary>
/// File &gt; Strip DQM/DQE Header... (version 4.0, US11.1): the dialog (its rows, defaults and problems, then the
/// window), and the command from the recording to the file, the log and the offer, on the synthetic DQE recording. The
/// strip itself is the core's (test_dqestrip.cpp holds it bit for bit, and test_dqelab.cpp on the lab recordings).
/// </summary>
[Collection(NativeCoreCollection.Name)]
public sealed class StripHeaderTests : IDisposable
{
    private readonly string _dir = TempFiles.NewPath("strip");

    public StripHeaderTests()
    {
        NativeCore.EnsureLoaded();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => TempFiles.DeleteDirectory(_dir, recursive: true);

    private static List<StripChannelRow> Rows(string path) =>
        Ch10File.Open(path).PcmChannels.Select(c => new StripChannelRow(c)).ToList();

    private static StripHeaderViewModel Dialog(FakeStripDialogs? dialogs = null) =>
        new(Repo.DqeSynthetic, Rows(Repo.DqeSynthetic), dialogs);

    // --- the dialog ---

    [Fact]
    public void ARowAChannelNoneCheckedEachOnTheStandardsSyncWordAndPayloadSize()
    {
        StripHeaderViewModel vm = Dialog();
        Assert.Equal(new[] { 2, 3, 4, 5 }, vm.Rows.Select(r => r.Channel.Id));
        Assert.All(vm.Rows, r => Assert.False(r.IsChecked));
        Assert.All(vm.Rows, r => Assert.Equal(("FAC4", "4096"), (r.SyncWord, r.PayloadBitsText)));
        StripChannelRow five = vm.Rows[3];
        Assert.StartsWith("Channel 5: ", five.Label, StringComparison.Ordinal);
        Assert.Equal("Sync Word of " + five.Label, five.SyncWordName);
        // The output: the recording's name with _stripped added, beside it.
        Assert.Equal(Path.Combine(Path.GetDirectoryName(Repo.DqeSynthetic)!, "dqe_synthetic_stripped.ch10"),
                     vm.OutputPath);
        Assert.Equal(@"D:\a\b_stripped.CH10", StripHeaderViewModel.DefaultOutput(@"D:\a\b.CH10"));
        Assert.Equal(@"D:\a\b.c_stripped.ch10", StripHeaderViewModel.DefaultOutput(@"D:\a\b.c.ch10"));
        // Nothing checked yet: Strip waits for a channel.
        Assert.False(vm.CanStrip);
        Assert.False(vm.StripCommand.CanExecute(null));
    }

    [Fact]
    public void WhatIsCheckedAndTypedIsTheStripAskedFor()
    {
        StripHeaderViewModel vm = Dialog();
        vm.Rows[1].IsChecked = true;
        vm.Rows[1].SyncWord = " eb90 ";
        vm.Rows[1].PayloadBitsText = "1024";
        vm.Rows[3].PayloadBitsText = "100";   // typed on a row left unchecked: not asked for, and not a problem
        vm.OutputPath = Path.Combine(_dir, "out.ch10");
        Assert.True(vm.CanStrip);
        StripRequest request = vm.ToRequest();
        Assert.Equal(Repo.DqeSynthetic, request.Input);
        Assert.Equal(Path.Combine(_dir, "out.ch10"), request.Output);
        Assert.Equal(new[] { new StripChannel(3, "eb90", 1024) }, request.Channels);
    }

    [Fact]
    public async Task AProblemIsShownAsItArisesAndHoldsStrip()
    {
        StripHeaderViewModel vm = Dialog();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal(new[] { "Check a channel to strip." }, vm.Problems);
        vm.Rows[3].IsChecked = true;
        Assert.Empty(vm.Problems);
        vm.Rows[3].IsChecked = false;
        Assert.Equal(new[] { "Check a channel to strip." }, vm.Problems);
        Assert.False(vm.StripCommand.CanExecute(null));
        Assert.Contains(nameof(StripHeaderViewModel.CanStrip), changed);

        vm.Rows[0].IsChecked = true;
        vm.Rows[0].SyncWord = "FAC";
        vm.Rows[0].PayloadBitsText = "1000";
        Assert.Equal(new[]
        {
            "Channel 2: the DQE sync word must be 4 hexadecimal digits (16 bits).",
            "Channel 2: Payload Size must be from 1024 to 16384 bits, in steps of 32.",
        }, vm.Problems);
        vm.Rows[0].SyncWord = "FAC4";
        vm.Rows[0].PayloadBitsText = "4k";
        Assert.Single(vm.Problems);
        vm.Rows[0].PayloadBitsText = "16384";
        Assert.Empty(vm.Problems);

        vm.OutputPath = "stripped.ch10";
        Assert.Equal(new[] { "The output must be a full path to a file (a drive or share, a folder and a name)." },
                     vm.Problems);
        vm.OutputPath = Repo.DqeSynthetic.ToUpperInvariant();
        Assert.Equal(new[] { "The output cannot be the recording it is made from." }, vm.Problems);
        await vm.OutputLookup;
        Assert.True(vm.OutputExists);
        vm.OutputPath = Path.Combine(_dir, "new.ch10");
        Assert.True(vm.CanStrip);
        await vm.OutputLookup;
        Assert.False(vm.OutputExists);
        // The disk is asked when the output changes, not at each key typed in a channel's fields.
        File.WriteAllBytes(vm.OutputPath, Array.Empty<byte>());
        vm.Rows[0].SyncWord = "FAC5";
        await vm.OutputLookup;
        Assert.False(vm.OutputExists);
        vm.OutputPath = Path.Combine(_dir, "other.ch10");
        vm.OutputPath = Path.Combine(_dir, "new.ch10");
        await vm.OutputLookup;
        Assert.True(vm.OutputExists);
        // Strip run anyway (a key, a test) is held by the same rule.
        vm.OutputPath = "";
        vm.StripCommand.Execute(null);
        Assert.False(vm.Accepted);
    }

    [Fact]
    public async Task BrowseStartsBesideTheOutputWithItsNameAndTakesWhatIsChosen()
    {
        var dialogs = new FakeStripDialogs { SavePath = Path.Combine(_dir, "chosen.ch10") };
        StripHeaderViewModel vm = Dialog(dialogs);
        await vm.BrowseCommand.ExecuteAsync(null);
        Assert.Equal((Path.GetDirectoryName(Repo.DqeSynthetic), "dqe_synthetic_stripped.ch10"),
                     Assert.Single(dialogs.Browsed));
        Assert.Equal(Path.Combine(_dir, "chosen.ch10"), vm.OutputPath);
        dialogs.SavePath = null;   // canceled: the path stays
        await vm.BrowseCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(_dir, "chosen.ch10"), vm.OutputPath);
        Assert.False(Dialog().BrowseCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void TheWindowShowsARowAChannelAndTheOutput()
    {
        StripHeaderViewModel vm = Dialog();
        var w = Shown(new StripHeaderWindow { DataContext = vm });
        using var closing = new Closing(w);
        Assert.Equal("Strip DQM/DQE Header", w.Title);
        Assert.Equal("dqe_synthetic.ch10", w.FindControl<TextBlock>("RecordingName")!.Text);
        CheckBox[] boxes = w.FindControl<ItemsControl>("Channels")!.GetVisualDescendants().OfType<CheckBox>().ToArray();
        Assert.Equal(vm.Rows.Select(r => r.Label), boxes.Select(b => (string)b.Content!));
        Assert.Equal(new bool?[] { false, false, false, false }, boxes.Select(b => b.IsChecked));
        TextBox[] fields = w.FindControl<ItemsControl>("Channels")!.GetVisualDescendants().OfType<TextBox>().ToArray();
        Assert.Equal(8, fields.Length);
        Assert.All(fields, f => Assert.True(f.IsEffectivelyEnabled));
        Assert.Equal(vm.OutputPath, w.FindControl<TextBox>("OutputBox")!.Text);
        TextBlock problems = w.FindControl<TextBlock>("Problems")!;
        Assert.True(problems.IsVisible);   // nothing checked yet
        Assert.False(w.FindControl<Button>("StripButton")!.IsEffectivelyEnabled);

        boxes[0].IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(problems.IsVisible);
        Assert.True(w.FindControl<Button>("StripButton")!.IsEffectivelyEnabled);

        // Checked and typed in the window, held by the view model; a problem shown and Strip held.
        fields[1].Text = "100";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, "100"), (vm.Rows[0].IsChecked, vm.Rows[0].PayloadBitsText));
        Assert.True(problems.IsVisible);
        Assert.Equal(vm.ProblemText, problems.Text);
        Assert.False(w.FindControl<Button>("StripButton")!.IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task TheDialogOpensModallyAndClosesOnStripAndTheOfferSaysWhichButton()
    {
        var owner = Shown(new Window());
        var dialogs = new WindowStripDialogs(owner);
        StripHeaderViewModel vm = Dialog();
        Task shown = dialogs.ShowStripAsync(vm);
        Dispatcher.UIThread.RunJobs();
        Window open = Assert.IsType<StripHeaderWindow>(owner.OwnedWindows.Single());
        vm.Rows[0].IsChecked = true;
        vm.StripCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await StreamWindowsTests.Closed(shown, "the strip dialog");
        Assert.True(vm.Accepted);
        Assert.False(open.IsVisible);

        foreach (bool openIt in new[] { true, false })
        {
            Task<bool> offer = dialogs.OfferOpenAsync(@"D:\out\x_stripped.ch10");
            Dispatcher.UIThread.RunJobs();
            var window = Assert.IsType<OpenStrippedWindow>(owner.OwnedWindows.Single());
            Assert.Equal("Wrote D:\\out\\x_stripped.ch10. Open it for analysis?", window.Message.Text);
            Assert.Equal(("Open", "Close"), ((string)window.OkButton.Content!, (string)window.CancelButton.Content!));
            (openIt ? window.OkButton : window.CancelButton).RaiseEvent(
                new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(openIt, await offer.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    // --- the command ---

    private static MainWindowViewModel MainWith(FakeStripDialogs dialogs, FakeProgressDialog? progress = null,
                                                string? picked = null, IStreamConfigurator? configurator = null) =>
        new(new MainWindowServices
        {
            Picker = new FakeRecordingPicker(picked ?? Repo.DqeSynthetic), StripDialogs = dialogs,
            ProcessingDialog = progress ?? new FakeProgressDialog(),
            Configurator = configurator ?? FakeConfigurator.Canceled(),
        });

    [AvaloniaFact]
    public async Task StripWritesTheFileSaysWhatItCutAndOffersToOpenIt()
    {
        string output = Path.Combine(_dir, "synthetic stripped.ch10");
        var dialogs = new FakeStripDialogs
        {
            OnShow = vm =>
            {
                vm.Rows[1].IsChecked = true;
                vm.Rows[1].PayloadBitsText = "1024";
                vm.Rows[3].IsChecked = true;
                vm.OutputPath = output;
                vm.StripCommand.Execute(null);
            },
        };
        var progress = new FakeProgressDialog();
        MainWindowViewModel main = MainWith(dialogs, progress);
        Assert.True(main.StripHeaderCommand.CanExecute(null));
        await main.StripHeaderCommand.ExecuteAsync(null);

        Assert.True(File.Exists(output));
        Assert.Equal(new[] { MainWindowViewModel.StrippingText }, progress.Shown);
        Assert.Equal(1, progress.Closed);
        string[] lines = main.Log.Entries.Select(e => e.Line).ToArray();
        Assert.Contains(lines, l => l.Contains(
            "Stripping DQM/DQE headers from dqe_synthetic.ch10 into " + output + "...", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Channel 3: 933 headers cut (24 by spacing alone), 0 bits copied " +
                                               "while unlocked", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Channel 5: 242 headers cut (5 by spacing alone)",
                                               StringComparison.Ordinal));
        Assert.EndsWith("Wrote " + output + ".", lines[^1], StringComparison.Ordinal);
        Assert.Equal(("Wrote synthetic stripped.ch10.", LogLevel.Success), (main.Status, main.StatusLevel));
        Assert.Equal(new[] { output }, dialogs.Offered);
        // Nothing analyzed: the offer was declined, and the plot is as it was.
        Assert.False(main.Plot.HasData);
        Assert.False(main.IsBusy);
    }

    [AvaloniaFact]
    public async Task TakingTheOfferOpensTheStrippedRecording()
    {
        string output = Path.Combine(_dir, "opened.ch10");
        var opened = new List<string>();
        var dialogs = new FakeStripDialogs
        {
            OnShow = vm =>
            {
                vm.Rows[0].IsChecked = true;
                vm.OutputPath = output;
                vm.StripCommand.Execute(null);
            },
            OpenIt = true,
        };
        MainWindowViewModel main = MainWith(dialogs, configurator: FakeConfigurator.From((path, file) =>
        {
            opened.Add(path);
            Assert.Equal(new[] { 2, 3, 4, 5 }, file.PcmChannels.Select(c => c.Id));
            return Task.FromResult<StreamsChoice?>(null);
        }));
        await main.StripHeaderAsync(Repo.DqeSynthetic);
        Assert.Equal(new[] { output }, opened);
    }

    [AvaloniaFact]
    public async Task CancelInTheProgressDialogDeletesThePartialFile()
    {
        // The PRN sample (81 MB), so that the strip is still going when Cancel is pressed.
        string output = Path.Combine(_dir, "canceled.ch10");
        var dialogs = new FakeStripDialogs
        {
            OnShow = vm =>
            {
                vm.Rows[0].IsChecked = true;
                vm.OutputPath = output;
                vm.StripCommand.Execute(null);
            },
        };
        var progress = new FakeProgressDialog { OnShow = p => p.CancelCommand.Execute(null) };
        MainWindowViewModel main = MainWith(dialogs, progress);
        await main.StripHeaderAsync(Repo.Prn);
        Assert.False(File.Exists(output));
        Assert.Equal(("Strip canceled; the partial file was deleted.", LogLevel.Warning),
                     (main.Status, main.StatusLevel));
        Assert.Contains(main.Log.Entries, e => e.Line.EndsWith("Strip canceled; the partial file was deleted.",
                                                               StringComparison.Ordinal));
        Assert.Empty(dialogs.Offered);
        Assert.False(main.IsBusy);
    }

    [AvaloniaFact]
    public async Task CanceledDialogsAndUnreadableRecordingsWriteNothing()
    {
        // The dialog canceled: nothing written, nothing said.
        string never = Path.Combine(_dir, "never.ch10");
        var dialogs = new FakeStripDialogs { OnShow = vm => vm.OutputPath = never };
        MainWindowViewModel main = MainWith(dialogs);
        int before = main.Log.Entries.Count;
        await main.StripHeaderAsync(Repo.DqeSynthetic);
        Assert.Single(dialogs.Shown);
        Assert.Equal(before, main.Log.Entries.Count);
        Assert.False(File.Exists(never));

        // Open's dialog canceled: the strip dialog is never shown.
        MainWindowViewModel none = new(new MainWindowServices
        {
            Picker = new FakeRecordingPicker(), StripDialogs = dialogs,
        });
        await none.StripHeaderCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Shown);

        // A file that is not a recording: said, and no dialog.
        string junk = Path.Combine(_dir, "junk.ch10");
        await File.WriteAllTextAsync(junk, new string('x', 100));
        await main.StripHeaderAsync(junk);
        Assert.Single(dialogs.Shown);
        Assert.Equal(LogLevel.Error, main.StatusLevel);
        Assert.StartsWith("ERROR: junk.ch10 could not be read: ", main.Status, StringComparison.Ordinal);

        // Without its dialogs, or without Open's picker, the command is unavailable.
        Assert.False(new MainWindowViewModel(new MainWindowServices { Picker = new FakeRecordingPicker() })
                         .StripHeaderCommand.CanExecute(null));
        Assert.False(new MainWindowViewModel(new MainWindowServices { StripDialogs = dialogs })
                         .StripHeaderCommand.CanExecute(null));
    }

    /// <summary>Strip DQM/DQE Header's dialogs without windows: the dialog answered by <see cref="OnShow"/> (left
    /// alone, it is canceled), Browse by <see cref="SavePath"/>, the offer by <see cref="OpenIt"/>.</summary>
    private sealed class FakeStripDialogs : IStripDialogs
    {
        public Action<StripHeaderViewModel>? OnShow { get; init; }

        public string? SavePath { get; set; }

        public bool OpenIt { get; init; }

        public List<StripHeaderViewModel> Shown { get; } = new();

        public List<(string? Folder, string Name)> Browsed { get; } = new();

        public List<string> Offered { get; } = new();

        public Task ShowStripAsync(StripHeaderViewModel vm)
        {
            Shown.Add(vm);
            OnShow?.Invoke(vm);
            return Task.CompletedTask;
        }

        public Task<string?> SaveStrippedAsAsync(string? folder, string suggestedName)
        {
            Browsed.Add((folder, suggestedName));
            return Task.FromResult(SavePath);
        }

        public Task<bool> OfferOpenAsync(string path)
        {
            Offered.Add(path);
            return Task.FromResult(OpenIt);
        }
    }
}
