using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Camplay;

public partial class OutputPanel
{
    private const int StarterCount = 3;
    private readonly List<BitmapSource?> customArtwork = [];
    private readonly List<Button> customTestButtons = [];
    private readonly ManualArtworkSelector manual = new();
    private bool editingArtwork;
    private bool hasManualArtwork;

    internal bool WantsArtworkInput => !disposed && hasManualArtwork && !IsWebcam && !demo && !editingArtwork;

    internal void OnArtworkInput(ArtworkButton button, bool pressed, ShortcutModifiers modifiers)
    {
        if (WantsArtworkInput) manual.Input(button, pressed, modifiers);
    }

    private void AddArtwork(object sender, RoutedEventArgs e) => EditArtwork(null);

    private void EditArtwork(int? index)
    {
        var current = index is int row ? settings.CustomArtwork[row] : null;
        var image = index is int existing ? customArtwork[existing] : null;
        var editor = new ArtworkEditor(host, current, image, rule => rule.Trigger != ArtworkTrigger.Microphone &&
            settings.CustomArtwork.Any(other => other != current && other.Trigger == rule.Trigger &&
                other.Code == rule.Code && other.Modifiers == rule.Modifiers));
        editingArtwork = true;
        manual.Reset();
        UpdateArtworkListening();
        try
        {
            if (editor.ShowDialog() != true || editor.Result is not { } result) return;
            if (index is int replace)
            {
                settings.CustomArtwork[replace] = result;
                customArtwork[replace] = editor.Artwork;
            }
            else
            {
                settings.CustomArtwork.Add(result);
                customArtwork.Add(editor.Artwork);
            }
            demo = false;
            testArtwork = null;
            BuildCustomArtworkRows();
            RefreshArtworkTriggers();
            Changed();
        }
        finally
        {
            editingArtwork = false;
            UpdateArtworkListening();
        }
    }

    private void RemoveArtwork(int index)
    {
        // Removing a binding leaves the original image file in place.
        settings.CustomArtwork.RemoveAt(index);
        customArtwork.RemoveAt(index);
        testArtwork = null;
        BuildCustomArtworkRows();
        RefreshArtworkTriggers();
        Changed();
    }

    private void BuildCustomArtworkRows()
    {
        CustomArtworkRows.Children.Clear();
        customTestButtons.Clear();
        for (var i = 0; i < settings.CustomArtwork.Count; i++)
        {
            var index = i;
            var id = StarterCount + i;
            var rule = settings.CustomArtwork[i];
            var row = new Grid { Margin = new Thickness(0, 1, 0, 7) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(39) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new Border
            {
                Width = 34, Height = 36, CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left,
                Background = (Brush)FindResource("Line"), Child = new Image { Source = ArtworkImage.Thumbnail(customArtwork[i]), Width = 30, Height = 32, Stretch = Stretch.Uniform }
            });
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 5, 0), ToolTip = rule.ImagePath };
            details.Children.Add(new TextBlock { Text = rule.Name, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
            details.Children.Add(new TextBlock
            {
                Text = customArtwork[i] == null ? "Image unavailable · edit to browse" : ArtworkEditor.Describe(rule),
                Style = (Style)FindResource("Quiet")
            });
            Grid.SetColumn(details, 1);
            row.Children.Add(details);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var edit = CustomRowAction("Edit", $"Edit {rule.Name}", () => EditArtwork(index));
            var test = CustomRowAction("Test", $"Test {rule.Name}", () => TestArtwork(id));
            customTestButtons.Add(test);
            var remove = CustomRowAction("×", $"Remove {rule.Name}", () => RemoveArtwork(index));
            actions.Children.Add(edit);
            actions.Children.Add(test);
            actions.Children.Add(remove);
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            CustomArtworkRows.Children.Add(row);
        }
        UpdateArtworkActions();
    }

    private static Button CustomRowAction(string label, string description, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(7, 4, 7, 4), ToolTip = description };
        AutomationProperties.SetName(button, description);
        button.Click += (_, _) => action();
        return button;
    }

    private void TestArtwork(int id)
    {
        testArtwork = testArtwork == id ? null : id;
        if (id >= StarterCount && demo)
        {
            demo = false;
            RefreshArtworkTriggers();
        }
        UpdateArtworkActions();
        InvalidateVideo();
    }

    private void RefreshVoiceRules()
    {
        var items = new List<VoiceArtwork>();
        if (!demo)
        {
            // With equal thresholds, the newest custom entry takes precedence.
            for (var i = customArtwork.Count - 1; i >= 0; i--)
            {
                var rule = settings.CustomArtwork[i];
                if (customArtwork[i] != null && rule.Trigger == ArtworkTrigger.Microphone)
                    items.Add(new(StarterCount + i, rule.Threshold));
            }
        }
        if (demo || artwork[(int)Pose.Loud] != null) items.Add(new((int)Pose.Loud, settings.Loud));
        if (demo || artwork[(int)Pose.Talking] != null) items.Add(new((int)Pose.Talking, settings.Talk));
        gate.Configure(items);
        SyncMicrophone();
    }

    private void RefreshArtworkTriggers()
    {
        RefreshVoiceRules();
        var buttons = new List<ManualArtwork>();
        for (var i = 0; i < customArtwork.Count; i++)
        {
            var rule = settings.CustomArtwork[i];
            if (customArtwork[i] != null && rule.Trigger != ArtworkTrigger.Microphone)
                buttons.Add(new(StarterCount + i, rule.Button, rule.Modifiers, rule.Toggle));
        }
        manual.Configure(buttons);
        hasManualArtwork = buttons.Count > 0;
        UpdateArtworkListening();
    }

    private void UpdateArtworkListening() => host.SyncArtworkInput();

    internal void UpdateBindingStatus(bool registrationFailed)
    {
        var failed = WantsArtworkInput && registrationFailed;
        BindingStatus.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        if (failed) BindingStatus.Text = "Could not start keyboard and mouse bindings. Reopen Camplay to try again.";
    }
}
