using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TmDq.App.ViewModels.Dialogs;

namespace TmDq.App.Views.Dialogs;

/// <summary>Several of a list of files: a label, Select All with a count, a box for each file, OK and Cancel. OK names
/// what it does ("Remove 3 Files") and is held while nothing is checked. A long list scrolls inside the window, which
/// keeps its size. Closes with the indexes checked, in the list's order, or null on Cancel.</summary>
public sealed class ChecklistWindow : PromptWindow<IReadOnlyList<int>?>
{
    /// <summary>How tall the list grows before it scrolls: about ten files.</summary>
    public const double ListMaxHeight = 300;

    /// <summary>The room kept at the list's right for its scroll bar.</summary>
    public const double ScrollGutter = Plot.PlotLegend.ScrollGutter;

    private readonly string _verb;
    private bool _setting;

    /// <param name="verb">What OK does, before the count: "Remove" reads "Remove 3 Files".</param>
    /// <param name="checkedAtStart">The indexes that start checked; one outside the list is passed over.</param>
    public ChecklistWindow(string title, string label, IReadOnlyList<string> choices,
                           IReadOnlyCollection<int> checkedAtStart, string verb) : base(title)
    {
        _verb = verb;
        // Wide enough for "Remove 12 Files", so OK does not jump as the count changes; Cancel matches it, as every
        // dialog's footer buttons are one width.
        OkButton.MinWidth = CancelButton.MinWidth = 120;
        Boxes = choices.Select((choice, i) =>
        {
            var box = new CheckBox
            {
                Content = new TextBlock
                {
                    // One line each, cut short (the box's template would wrap it otherwise).
                    Text = choice, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 420
                },
                IsChecked = checkedAtStart.Contains(i),
            };
            ToolTip.SetTip(box, choice);   // the whole name when a long one is cut short
            AutomationProperties.SetName(box, choice);
            box.IsCheckedChanged += (_, _) => Refresh();
            return box;
        }).ToList();

        SelectAll = new CheckBox { Content = "Select All" };
        AutomationProperties.SetName(SelectAll, "Select All");
        // Its own click decides: with every file checked it clears them all, otherwise (none, or some) it checks
        // them all. The box's own toggle is overwritten by Refresh.
        SelectAll.Click += (_, _) =>
        {
            bool check = Model().SelectAllChecks;
            _setting = true;
            foreach (CheckBox b in Boxes) b.IsChecked = check;
            _setting = false;
            Refresh();
        };
        Count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        Count.Bind(TextBlock.ForegroundProperty, Count.GetResourceObservable("TextFillColorSecondaryBrush"));

        // The right margin is the scroll bar's gutter (Fluent's is 16 px), so the bar never covers a name.
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, ScrollGutter, 0) };
        foreach (CheckBox b in Boxes) list.Children.Add(b);
        List = new ScrollViewer
        {
            Content = list, MaxHeight = ListMaxHeight, MinWidth = 320,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AutomationProperties.SetName(List, label.TrimEnd(':', ' ', '?'));

        var header = new DockPanel();
        DockPanel.SetDock(Count, Dock.Right);
        header.Children.Add(Count);
        header.Children.Add(SelectAll);

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });
        body.Children.Add(header);
        body.Children.Add(new Separator());
        body.Children.Add(List);
        Lay(body);
        Refresh();
    }

    /// <summary>A box for each file, in the list's order.</summary>
    public IReadOnlyList<CheckBox> Boxes { get; }

    /// <summary>Checks every file, or clears them when every one is checked; partly filled while some are.</summary>
    public CheckBox SelectAll { get; }

    /// <summary>"3 of 12".</summary>
    public TextBlock Count { get; }

    /// <summary>The boxes, scrolling past <see cref="ListMaxHeight"/>.</summary>
    public ScrollViewer List { get; }

    // The rules for the boxes as they are checked now.
    private ChecklistViewModel Model() => new(_verb, Boxes.Count, Boxes.Count(b => b.IsChecked == true));

    private void Refresh()
    {
        if (_setting) return;
        ChecklistViewModel model = Model();
        SelectAll.IsChecked = model.SelectAll;
        Count.Text = model.CountText;
        OkButton.IsEnabled = model.CanAccept;
        OkButton.Content = model.OkText;
    }

    protected override IReadOnlyList<int>? Answer() =>
        Enumerable.Range(0, Boxes.Count).Where(i => Boxes[i].IsChecked == true).ToList();
}
