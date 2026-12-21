using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TmDq.App.ViewModels.Dialogs;

namespace TmDq.App.Views.Dialogs;

/// <summary>The offer once Strip DQM/DQE Header has written its file (US11.1): Open, to analyze it now, or Close.
/// Closes with true for Open.</summary>
public sealed class OpenStrippedWindow : PromptWindow<bool?>
{
    public OpenStrippedWindow(string path) : base(StripHeaderViewModel.Title)
    {
        OkButton.Content = "Open";
        CancelButton.Content = "Close";
        Message = new TextBlock
        {
            Text = StripHeaderViewModel.OfferText(path), TextWrapping = TextWrapping.Wrap, MaxWidth = 480,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(Message, "Stripped recording written");
        Lay(Message);
    }

    public TextBlock Message { get; }

    protected override bool? Answer() => true;
}
