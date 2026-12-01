using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Camplay;

internal sealed record StarterEdit(string Name, string? Path, Pose Pose, double Threshold = 0, double Minimum = 0, double Maximum = 0);

public partial class ArtworkEditor : Window
{
    private static readonly (int Code, string Name)[] MouseChoices =
        [(1, "Left click"), (2, "Right click"), (4, "Middle click"), (5, "Mouse button 4"), (6, "Mouse button 5")];
    private readonly Func<ArtworkRule, bool> isDuplicate;
    private readonly StarterEdit? starter;
    private int keyCode;
    private ShortcutModifiers keyModifiers;
    private bool recording;
    private string? path;
    internal BitmapSource? Artwork { get; private set; }
    internal ArtworkRule? Result { get; private set; }
    internal StarterEdit? StarterResult { get; private set; }

    internal ArtworkEditor(Window owner, ArtworkRule? existing, BitmapSource? image, Func<ArtworkRule, bool>? isDuplicate = null,
        StarterEdit? starter = null)
    {
        this.isDuplicate = isDuplicate ?? (_ => false);
        this.starter = starter;
        InitializeComponent();
        Owner = owner;
        TriggerChoice.ItemsSource = new[] { "Microphone level", "Keyboard shortcut", "Mouse button" };
        MouseChoice.ItemsSource = MouseChoices.Select(choice => choice.Name);
        MouseChoice.SelectedIndex = 0;
        if (existing != null)
        {
            Title = "Edit artwork";
            SaveButton.Content = "Save artwork";
            ArtworkName.Text = existing.Name;
            Threshold.Value = existing.Threshold;
            ToggleChoice.IsChecked = existing.Toggle;
            if (existing.Trigger == ArtworkTrigger.Keyboard)
            {
                keyCode = existing.Code;
                keyModifiers = existing.Modifiers;
            }
            if (existing.Trigger == ArtworkTrigger.Mouse)
                MouseChoice.SelectedIndex = Array.FindIndex(MouseChoices, choice => choice.Code == existing.Code);
            SetImage(existing.ImagePath, image);
        }
        ThresholdChanged(this, new(0, Threshold.Value));
        TriggerChoice.SelectedIndex = (int)(existing?.Trigger ?? ArtworkTrigger.Microphone);
        if (starter != null)
        {
            Title = "Edit artwork";
            SaveButton.Content = "Save artwork";
            ArtworkName.Text = starter.Name;
            if (starter.Path != null) SetImage(starter.Path, image);
            TriggerChoice.Visibility = Visibility.Collapsed;
            StarterTrigger.Visibility = Visibility.Visible;
            StarterTrigger.Text = starter.Pose == Pose.Idle ? "Fallback when no other pose is active" : "Microphone level";
            MicControls.Visibility = starter.Pose == Pose.Idle ? Visibility.Collapsed : Visibility.Visible;
            if (starter.Pose != Pose.Idle)
            {
                Threshold.Minimum = starter.Minimum;
                Threshold.Maximum = starter.Maximum;
                Threshold.Value = starter.Threshold;
            }
        }
    }

    internal static string Describe(ArtworkRule rule)
    {
        if (rule.Trigger == ArtworkTrigger.Microphone) return $"Mic ≥ {rule.Threshold} dBFS";
        var input = rule.Trigger == ArtworkTrigger.Mouse
            ? MouseChoices.First(choice => choice.Code == rule.Code).Name
            : KeyName(rule.Code, rule.Modifiers);
        return $"{input} · {(rule.Toggle ? "Toggle" : "Hold")}";
    }

    private static string KeyName(int code, ShortcutModifiers modifiers)
    {
        var key = KeyInterop.KeyFromVirtualKey(code);
        var name = key is >= Key.D0 and <= Key.D9 ? (key - Key.D0).ToString() : key.ToString();
        return ((modifiers & ShortcutModifiers.Control) != 0 ? "Ctrl+" : "")
            + ((modifiers & ShortcutModifiers.Alt) != 0 ? "Alt+" : "")
            + ((modifiers & ShortcutModifiers.Shift) != 0 ? "Shift+" : "")
            + ((modifiers & ShortcutModifiers.Windows) != 0 ? "Win+" : "") + name;
    }

    private void TriggerChanged(object sender, RoutedEventArgs e)
    {
        EndRecording();
        var trigger = (ArtworkTrigger)TriggerChoice.SelectedIndex;
        MicControls.Visibility = trigger == ArtworkTrigger.Microphone ? Visibility.Visible : Visibility.Collapsed;
        KeyboardControls.Visibility = trigger == ArtworkTrigger.Keyboard ? Visibility.Visible : Visibility.Collapsed;
        MouseControls.Visibility = trigger == ArtworkTrigger.Mouse ? Visibility.Visible : Visibility.Collapsed;
        PressControls.Visibility = trigger == ArtworkTrigger.Microphone ? Visibility.Collapsed : Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void ThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThresholdValue != null) ThresholdValue.Text = $"{e.NewValue:0} dBFS";
    }

    private void SetImage(string imagePath, BitmapSource? image)
    {
        path = imagePath;
        Artwork = image;
        Thumbnail.Source = ArtworkImage.Thumbnail(image);
        ImageName.Text = image == null ? "Image unavailable. Browse again." : Path.GetFileName(imagePath);
        ImageName.ToolTip = imagePath;
    }

    private void BrowseImage(object sender, RoutedEventArgs e)
    {
        EndRecording();
        var selected = ArtworkImage.Choose(this, "Choose artwork");
        if (selected == null) return;
        var image = ArtworkImage.Read(selected);
        if (image == null) { ShowError("Could not open that file. Choose a readable image."); return; }
        if (starter == null && string.IsNullOrWhiteSpace(ArtworkName.Text))
            ArtworkName.Text = ArtworkRule.CleanName(Path.GetFileNameWithoutExtension(selected)) ?? "";
        SetImage(selected, image);
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void BeginRecording(object sender, RoutedEventArgs e)
    {
        if (recording) { EndRecording(); return; }
        recording = true;
        ShortcutName.Text = "Press a key or key combo…";
        RecordButton.Content = "Stop listening";
        ErrorText.Visibility = Visibility.Collapsed;
        RecordButton.Focus();
    }

    private void EndRecording()
    {
        recording = false;
        ShortcutName.Text = keyCode == 0 ? "No shortcut set" : KeyName(keyCode, keyModifiers);
        RecordButton.Content = keyCode == 0 ? "Set shortcut" : "Change shortcut";
    }

    private void RecordKey(object sender, KeyEventArgs e)
    {
        if (!recording) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (e.IsRepeat) return;
        if (key == Key.Escape) { EndRecording(); return; }
        var code = KeyInterop.VirtualKeyFromKey(key);
        if (code == 0 || ArtworkRule.IsModifierKey(code)) return;
        keyCode = code;
        keyModifiers = (ShortcutModifiers)Keyboard.Modifiers;
        EndRecording();
    }

    private void SaveArtwork(object sender, RoutedEventArgs e)
    {
        EndRecording();
        var name = ArtworkRule.CleanName(ArtworkName.Text);
        if (starter != null)
        {
            StarterResult = starter with { Name = name ?? starter.Pose.ToString(), Path = path, Threshold = Threshold.Value };
            DialogResult = true;
            return;
        }
        if (path == null) { ShowError("Choose an image before saving."); return; }
        var trigger = (ArtworkTrigger)TriggerChoice.SelectedIndex;
        var selection = new ArtworkRule
        {
            ImagePath = path,
            Label = name,
            Trigger = trigger,
            Threshold = (int)Threshold.Value,
            Code = trigger == ArtworkTrigger.Mouse ? MouseChoices[MouseChoice.SelectedIndex].Code : keyCode,
            Modifiers = trigger == ArtworkTrigger.Keyboard ? keyModifiers : ShortcutModifiers.None,
            Toggle = trigger != ArtworkTrigger.Microphone && ToggleChoice.IsChecked == true
        };
        if (!selection.Normalize()) { ShowError("Set a keyboard shortcut before saving."); return; }
        if (isDuplicate(selection)) { ShowError("Another artwork already uses that button or shortcut."); return; }
        Result = selection;
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
