using System.Threading.Tasks;
using TmDq.App.ViewModels.Dialogs;

namespace TmDq.App.Services;

/// <summary>Strip DQM/DQE Header's dialogs (version 4.0, US11.1): an interface so the command can be tested without
/// windows.</summary>
public interface IStripDialogs
{
    /// <summary>Shows the strip dialog modally; returns when it closes (<see cref="DialogViewModel.Accepted"/> says
    /// how).</summary>
    Task ShowStripAsync(StripHeaderViewModel vm);

    /// <summary>Browse: where to write the stripped recording, starting in <paramref name="folder"/> with
    /// <paramref name="suggestedName"/>; null if the user canceled.</summary>
    Task<string?> SaveStrippedAsAsync(string? folder, string suggestedName);

    /// <summary>The offer once the file is written: true to open it for analysis.</summary>
    Task<bool> OfferOpenAsync(string path);
}
