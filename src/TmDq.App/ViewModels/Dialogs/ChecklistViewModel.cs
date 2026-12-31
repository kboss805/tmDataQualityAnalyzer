using System.Globalization;

namespace TmDq.App.ViewModels.Dialogs;

/// <summary>The rules of the checklist prompt with <paramref name="Checked"/> of its <paramref name="Total"/> files
/// checked: the count, Select All's state and what its click does, and what OK says and when it is held.</summary>
/// <param name="Verb">What OK does, before the count: "Remove" reads "Remove 3 Files".</param>
public sealed record ChecklistViewModel(string Verb, int Total, int Checked)
{
    /// <summary>Select All's box: checked with every file, empty with none, else partly filled.</summary>
    public bool? SelectAll => Checked == 0 ? false : Checked == Total ? true : null;

    /// <summary>What Select All's click makes every box: cleared when every file is checked, else checked.</summary>
    public bool SelectAllChecks => !(Total > 0 && Checked == Total);

    /// <summary>"3 of 12".</summary>
    public string CountText => string.Create(CultureInfo.InvariantCulture, $"{Checked} of {Total}");

    public bool CanAccept => Checked > 0;

    public string OkText => Checked == 0 ? Verb
        : string.Create(CultureInfo.InvariantCulture, $"{Verb} {Checked} {(Checked == 1 ? "File" : "Files")}");
}
