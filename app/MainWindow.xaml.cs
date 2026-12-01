using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Camplay;

public partial class MainWindow : Window
{
    private readonly OutputWorkspace workspace = OutputWorkspace.Load();
    private readonly Dictionary<Guid, OutputPanel> panels = [];
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private ArtworkInput? artworkInput;
    private Guid? cameraSetupTab;
    private bool workspaceDirty;
    internal SharedInputs Inputs { get; } = new();
    internal bool CameraSetupBusy => cameraSetupTab != null;
    internal bool Installing(Guid id) => cameraSetupTab == id;

    public MainWindow()
    {
        InitializeComponent();
        saveTimer.Tick += (_, _) => SaveWorkspace();
        StateChanged += (_, _) => UpdateEditorVisibility();
        IsVisibleChanged += (_, _) => UpdateEditorVisibility();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
            artworkInput = new(source, (button, pressed, modifiers) =>
            {
                foreach (var panel in panels.Values) panel.OnArtworkInput(button, pressed, modifiers);
            });
    }

    internal void SyncArtworkInput()
    {
        var enabled = panels.Values.Any(panel => panel.WantsArtworkInput);
        var failure = artworkInput?.SetListening(enabled) != true && enabled;
        foreach (var panel in panels.Values) panel.UpdateBindingStatus(failure);
    }

    private OutputPanel? SelectedPanel => Tabs.SelectedItem is ListBoxItem { Tag: Guid id } && panels.TryGetValue(id, out var panel) ? panel : null;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (panels.Count != 0) return;
        var selected = workspace.Selected;
        foreach (var tab in workspace.Tabs) AddPanel(tab);
        Tabs.SelectedItem = Tabs.Items.OfType<ListBoxItem>().First(item => Equals(item.Tag, selected));
    }

    private OutputPanel AddPanel(OutputTab tab)
    {
        var panel = new OutputPanel(this, tab) { Visibility = Visibility.Collapsed };
        panels.Add(tab.Id, panel);
        Outputs.Children.Add(panel);
        Tabs.Items.Add(new ListBoxItem { Tag = tab.Id, Content = TabLabel(tab.Name), ToolTip = $"{tab.Name} · OBS: {tab.DeviceName}" });
        return panel;
    }

    private static TextBlock TabLabel(string name) => new() { Text = name, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };

    private void SelectTab(object sender, SelectionChangedEventArgs e)
    {
        var selected = SelectedPanel;
        foreach (var panel in panels.Values) panel.Visibility = panel == selected ? Visibility.Visible : Visibility.Collapsed;
        UpdateEditorVisibility();
        if (selected != null)
        {
            Tabs.ScrollIntoView(Tabs.SelectedItem);
            if (workspace.Selected != selected.Tab.Id)
            {
                workspace.Selected = selected.Tab.Id;
                ScheduleSave();
            }
        }
        UpdateActions();
    }

    private void UpdateEditorVisibility()
    {
        var visible = WindowState != WindowState.Minimized && IsVisible ? SelectedPanel : null;
        foreach (var panel in panels.Values) panel.SetEditorVisible(panel == visible);
    }

    private async void AddTab(object sender, RoutedEventArgs e)
    {
        Inputs.ListDevices(refresh: true);
        var panel = AddPanel(workspace.Add());
        Tabs.SelectedIndex = Tabs.Items.Count - 1;
        // Keep the tab and settings if Windows registration is canceled.
        if (SaveWorkspace()) await ChangeCameraAsync(panel);
    }

    private void RenameTab(object sender, RoutedEventArgs e)
    {
        if (SelectedPanel is not { } panel || Tabs.SelectedItem is not ListBoxItem item) return;
        var box = new TextBox { Text = panel.Tab.Name, MaxLength = OutputTab.MaxNameLength, Padding = new(6), Margin = new(0, 0, 0, 12) };
        System.Windows.Automation.AutomationProperties.SetName(box, "Tab name");
        var body = new StackPanel { Margin = new(18) };
        body.Children.Add(box);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new(0, 0, 6, 0) };
        var save = new Button { Content = "Rename", IsDefault = true };
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        body.Children.Add(actions);
        var dialog = new Window
        {
            Title = "Rename output tab", Width = 350, SizeToContent = SizeToContent.Height, Owner = this,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = Background, Content = body
        };
        save.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(box.Text)) dialog.DialogResult = true; };
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dialog.ShowDialog() != true) return;
        panel.Tab.Name = box.Text.Trim();
        item.Content = TabLabel(panel.Tab.Name);
        item.ToolTip = $"{panel.Tab.Name} · OBS: {panel.Tab.DeviceName}";
        SaveWorkspace();
    }

    private async void RemoveTab(object sender, RoutedEventArgs e)
    {
        if (SelectedPanel is not { } panel || panel.Tab.Id == OutputTab.FirstId || CameraSetupBusy) return;
        if (MessageBox.Show(this, $"Remove ‘{panel.Tab.Name}’ and its {panel.Tab.DeviceName} device from OBS? Its artwork files will stay on disk.",
            "Remove output tab", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (CameraSetup.Status(panel.Tab.Id).HasRegistration && !await ChangeCameraAsync(panel, remove: true)) return;
        var item = Tabs.Items.OfType<ListBoxItem>().First(entry => Equals(entry.Tag, panel.Tab.Id));
        if (ReferenceEquals(Tabs.SelectedItem, item)) Tabs.SelectedIndex = Math.Max(0, Tabs.SelectedIndex - 1);
        Tabs.Items.Remove(item);
        panels.Remove(panel.Tab.Id);
        workspace.Tabs.Remove(panel.Tab);
        panel.Dispose();
        Outputs.Children.Remove(panel);
        SyncArtworkInput();
        SaveWorkspace();
    }

    internal async Task<bool> ChangeCameraAsync(OutputPanel panel, bool remove = false)
    {
        if (CameraSetupBusy) return false;
        cameraSetupTab = panel.Tab.Id;
        UpdateActions();
        try
        {
            var code = await CameraSetup.ChangeAsync(panel.Tab, remove);
            panel.SetNotice(code == 0 ? $"{panel.Tab.DeviceName} {(remove ? "removed" : "installed")}. Reopen OBS to refresh devices."
                : $"Camera setup failed (0x{code:X8}). Close OBS and try again.");
            return code == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { panel.SetNotice("Camera setup was canceled."); return false; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { panel.SetNotice("Could not start camera setup."); return false; }
        finally { cameraSetupTab = null; UpdateActions(); }
    }

    private void UpdateActions()
    {
        AddButton.IsEnabled = !CameraSetupBusy;
        RenameButton.IsEnabled = SelectedPanel != null;
        RemoveButton.IsEnabled = !CameraSetupBusy && SelectedPanel is { Tab.Number: > 1 };
        foreach (var panel in panels.Values) panel.UpdateRegistration();
    }

    internal void ScheduleSave()
    {
        workspaceDirty = true;
        saveTimer.Stop();
        saveTimer.Start();
    }

    private bool SaveWorkspace()
    {
        saveTimer.Stop();
        workspaceDirty = true;
        try { workspace.Save(); workspaceDirty = false; return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { SelectedPanel?.SetNotice("Camplay could not save its output tabs."); return false; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (workspaceDirty) SaveWorkspace();
        artworkInput?.Dispose();
        foreach (var panel in panels.Values) panel.Dispose();
    }
}
