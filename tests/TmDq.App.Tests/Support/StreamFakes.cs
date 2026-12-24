using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TmDq.App.Services;
using TmDq.App.ViewModels.Dialogs;

namespace TmDq.App.Tests;

/// <summary>Answers the stream dialogs as a user would, through the view model each is handed.</summary>
internal sealed class FakeStreamDialogs : IStreamDialogs
{
    public Func<ConfigureStreamsViewModel, Task>? OnConfigure { get; set; }

    public Func<StreamSetupViewModel, Task>? OnEdit { get; set; }

    public List<StreamSetupViewModel> Edited { get; } = new();

    public int ConfigureCalls { get; private set; }

    public async Task ConfigureStreamsAsync(ConfigureStreamsViewModel vm)
    {
        ConfigureCalls++;
        if (OnConfigure is not null) await OnConfigure(vm);
    }

    public async Task EditStreamAsync(StreamSetupViewModel vm)
    {
        Edited.Add(vm);
        if (OnEdit is not null) await OnEdit(vm);
    }

    public Func<BerSetupViewModel, Task>? OnEditBer { get; set; }

    public List<BerSetupViewModel> EditedBer { get; } = new();

    public async Task EditBerStreamAsync(BerSetupViewModel vm)
    {
        EditedBer.Add(vm);
        if (OnEditBer is not null) await OnEditBer(vm);
    }

    public Func<DqeSetupViewModel, Task>? OnEditDqe { get; set; }

    public List<DqeSetupViewModel> EditedDqe { get; } = new();

    public async Task EditDqeStreamAsync(DqeSetupViewModel vm)
    {
        EditedDqe.Add(vm);
        if (OnEditDqe is not null) await OnEditDqe(vm);
    }

    public Func<ExtractCalibrationViewModel, Task>? OnExtract { get; set; }

    public List<ExtractCalibrationViewModel> Extracted { get; } = new();

    public List<(string Title, string Text)> Reports { get; } = new();

    public async Task ExtractCalibrationAsync(ExtractCalibrationViewModel vm)
    {
        Extracted.Add(vm);
        if (OnExtract is not null) await OnExtract(vm);
    }

    public Task ShowReportAsync(string title, string text)
    {
        Reports.Add((title, text));
        return Task.CompletedTask;
    }

    /// <summary>A Bit Error Rate setup dialog answered by changing it with <paramref name="change"/> and pressing
    /// OK.</summary>
    public static Func<BerSetupViewModel, Task> OkBer(Action<BerSetupViewModel>? change = null) => vm =>
    {
        change?.Invoke(vm);
        vm.OkCommand.Execute(null);
        return Task.CompletedTask;
    };

    /// <summary>A DQM/DQE setup dialog answered by changing it with <paramref name="change"/> and pressing
    /// OK.</summary>
    public static Func<DqeSetupViewModel, Task> OkDqe(Action<DqeSetupViewModel>? change = null) => vm =>
    {
        change?.Invoke(vm);
        vm.OkCommand.Execute(null);
        return Task.CompletedTask;
    };

    /// <summary>A setup dialog answered by changing it with <paramref name="change"/> and pressing OK.</summary>
    public static Func<StreamSetupViewModel, Task> Ok(Action<StreamSetupViewModel>? change = null) => vm =>
    {
        change?.Invoke(vm);
        vm.OkCommand.Execute(null);
        return Task.CompletedTask;
    };
}

/// <summary>A file dialog that gives the next queued answer (null is a cancel) and records what it was asked.</summary>
internal sealed class FakeFilePicker : ISettingsFilePicker
{
    private readonly Queue<string?> _answers;

    public FakeFilePicker(params string?[] answers) => _answers = new Queue<string?>(answers);

    public List<(string Kind, string Title, string? Folder)> Asked { get; } = new();

    public Task<string?> OpenAsync(string title, string? folder)
    {
        Asked.Add(("open", title, folder));
        return Task.FromResult(_answers.Count > 0 ? _answers.Dequeue() : null);
    }

    public Task<string?> SaveAsync(string title, string? folder)
    {
        Asked.Add(("save", title, folder));
        return Task.FromResult(_answers.Count > 0 ? _answers.Dequeue() : null);
    }
}
