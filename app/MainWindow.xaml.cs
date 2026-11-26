using Microsoft.Win32;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Camplay;

public partial class MainWindow : Window
{
    private readonly Settings settings = Settings.Load();
    private readonly Renderer renderer = new();
    private readonly InputSession camera = new(true);
    private readonly InputSession microphone = new(false);
    private readonly VoiceGate gate = new();
    private readonly BitmapSource?[] artwork = new BitmapSource?[3];
    private readonly TextBlock[] artworkLabels = new TextBlock[3];
    private readonly Image[] thumbnails = new Image[3];
    private readonly Button[] testButtons = new Button[3];
    private readonly Button[] clearButtons = new Button[3];
    private readonly DispatcherTimer videoTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private FrameOutput? output;
    private BitmapSource? previousImage;
    private Pose previousPose;
    private Pose? testPose;
    private bool demo;
    private bool dirty = true;
    private bool pendingFrame = true;
    private bool ready;
    private bool refreshing;
    private bool installingCamera;
    private string? cameraListError;
    private string? micListError;
    private string? outputError;
    private long lastSend;

    public MainWindow() => InitializeComponent();

    private bool IsWebcam => settings.Mode == "Webcam";
    private Framing ActiveFraming => IsWebcam ? settings.Webcam : settings.Avatar;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (ready) return;
        settings.Mode = IsWebcam ? "Webcam" : "Avatar";
        WebcamMode.IsChecked = IsWebcam;
        AvatarMode.IsChecked = !IsWebcam;
        BackgroundChoice.ItemsSource = new[] { "Black", "Green screen", "Blue screen", "Slate" };
        BackgroundChoice.SelectedItem = settings.Background;
        if (BackgroundChoice.SelectedIndex < 0) BackgroundChoice.SelectedIndex = 0;
        Preview.Source = renderer.Preview;
        BuildArtworkRows();
        for (var i = 0; i < artwork.Length; i++) LoadArtwork(i, settings.Images[i]);
        SliderRow(WebcamSliders, "Opacity", 0, 100, settings.Opacity, "%", value => settings.Opacity = value);
        SliderRow(WebcamSliders, "Brightness", -60, 60, settings.Brightness, "%", value => settings.Brightness = value);
        SliderRow(WebcamSliders, "Contrast", 25, 200, settings.Contrast, "%", value => settings.Contrast = value);
        SliderRow(WebcamSliders, "Saturation", 0, 200, settings.Saturation, "%", value => settings.Saturation = value);
        BuildVoiceSliders();
        try { output = new FrameOutput(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        { outputError = $"Shared video could not start. Restart Camplay. ({ex.Message})"; }
        UpdateRegistration();
        ApplyMode();
        Notice.Text = Settings.LoadError ?? "";
        videoTimer.Tick += (_, _) => UpdateVideo();
        saveTimer.Tick += (_, _) => SaveSettings();
        ready = true;
        videoTimer.Start();
        await RefreshDevices();
    }

    private void BuildArtworkRows()
    {
        for (var i = 0; i < artwork.Length; i++)
        {
            var index = i;
            var name = ((Pose)i).ToString();
            var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(39) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var thumbnail = new Image { Width = 30, Height = 32, Stretch = Stretch.Uniform };
            thumbnails[i] = thumbnail;
            row.Children.Add(new Border
            {
                Width = 34, Height = 36, CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left,
                Background = (Brush)FindResource("Line"), Child = thumbnail
            });
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 5, 0) };
            details.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.Medium });
            artworkLabels[i] = new TextBlock { Style = (Style)FindResource("Quiet"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            details.Children.Add(artworkLabels[i]);
            Grid.SetColumn(details, 1);
            row.Children.Add(details);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var pick = new Button { Content = "Browse", Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(7, 4, 7, 4) };
            AutomationProperties.SetName(pick, $"Browse for {name.ToLowerInvariant()} image");
            pick.Click += (_, _) => PickArtwork(index);
            actions.Children.Add(pick);
            testButtons[i] = new Button { Content = "Test", Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(7, 4, 7, 4) };
            AutomationProperties.SetName(testButtons[i], $"Test {name.ToLowerInvariant()} pose");
            testButtons[i].Click += (_, _) =>
            {
                testPose = testPose == (Pose)index ? null : (Pose)index;
                UpdateArtworkActions();
                dirty = true;
            };
            actions.Children.Add(testButtons[i]);
            clearButtons[i] = new Button { Content = "×", Padding = new Thickness(7, 4, 7, 4), ToolTip = $"Clear {name.ToLowerInvariant()} image" };
            AutomationProperties.SetName(clearButtons[i], $"Clear {name.ToLowerInvariant()} image");
            clearButtons[i].Click += (_, _) => { LoadArtwork(index, null); Changed(); };
            actions.Children.Add(clearButtons[i]);
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            PoseRows.Children.Add(row);
        }
        UpdateArtworkActions();
    }

    private void PickArtwork(int index)
    {
        var picker = new OpenFileDialog
        {
            Title = $"Choose the {((Pose)index).ToString().ToLowerInvariant()} drawing",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true) return;
        if (!LoadArtwork(index, picker.FileName, retainOnError: true)) return;
        demo = false;
        UpdateArtworkActions();
        Notice.Text = "";
        Changed();
    }

    private bool LoadArtwork(int index, string? path, bool retainOnError = false)
    {
        BitmapImage? image = null;
        if (path != null)
        {
            try
            {
                using var file = File.OpenRead(path);
                // Load the pixels now so Camplay releases the original file immediately.
                var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                var source = decoder.Frames[0];
                var max = Math.Max(source.PixelWidth, source.PixelHeight);
                file.Position = 0;
                image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = file;
                if (max > 2560)
                {
                    if (source.PixelWidth >= source.PixelHeight) image.DecodePixelWidth = 2560;
                    else image.DecodePixelHeight = 2560;
                }
                image.EndInit();
                image.Freeze();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException or InvalidOperationException or OverflowException)
            {
                if (retainOnError)
                {
                    Notice.Text = $"Could not open {Path.GetFileName(path)}. Choose a readable image.";
                    return false;
                }
                image = null;
            }
        }
        settings.Images[index] = path;
        artwork[index] = image;
        thumbnails[index].Source = image;
        artworkLabels[index].Text = path == null ? "No image" : image == null ? "Unavailable · browse again" : Path.GetFileName(path);
        artworkLabels[index].ToolTip = path;
        UpdateArtworkActions();
        return true;
    }

    private void UpdateArtworkActions()
    {
        SampleButton.Content = demo ? "Stop sample" : "Try sample";
        for (var i = 0; i < artwork.Length; i++)
        {
            testButtons[i].IsEnabled = demo || artwork[i] != null;
            testButtons[i].Content = testPose == (Pose)i ? "Live" : "Test";
            clearButtons[i].IsEnabled = settings.Images[i] != null;
        }
        if (testPose is Pose test && !demo && artwork[(int)test] == null)
        {
            testPose = null;
            testButtons[(int)test].Content = "Test";
        }
    }

    private void ToggleSample(object sender, RoutedEventArgs e)
    {
        demo = !demo;
        testPose = null;
        UpdateArtworkActions();
        dirty = true;
    }

    private void BuildVoiceSliders()
    {
        Slider? loudSlider = null;
        SliderRow(VoiceSliders, "Talking threshold", Settings.MinTalk, Settings.MaxLoud - Settings.ThresholdGap, settings.Talk, " dB", value =>
        {
            settings.Talk = value;
            if (loudSlider != null) loudSlider.Minimum = value + Settings.ThresholdGap;
            gate.Reset();
        });
        loudSlider = SliderRow(VoiceSliders, "Loud threshold", settings.Talk + Settings.ThresholdGap, Settings.MaxLoud, settings.Loud, " dB", value =>
        {
            settings.Loud = value;
            gate.Reset();
        });
        SliderRow(VoiceSliders, "Hold time", 0, 600, settings.HoldMs, " ms", value => settings.HoldMs = (int)value, 10);
    }

    private Slider SliderRow(Panel panel, string title, double min, double max, double initial, string unit, Action<double> set, double steps = 1)
    {
        var row = new DockPanel();
        var valueText = new TextBlock { Text = $"{initial:0}{unit}", Style = (Style)FindResource("Quiet"), TextAlignment = TextAlignment.Right };
        DockPanel.SetDock(valueText, Dock.Right);
        row.Children.Add(valueText);
        row.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Quiet") });
        panel.Children.Add(row);
        var slider = new Slider { Minimum = min, Maximum = max, Value = initial, TickFrequency = steps };
        AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, args) =>
        {
            valueText.Text = $"{args.NewValue:0}{unit}";
            set(args.NewValue);
            Changed();
        };
        panel.Children.Add(slider);
        return slider;
    }

    private void BuildFramingSliders()
    {
        var frame = ActiveFraming;
        FramingSliders.Children.Clear();
        SliderRow(FramingSliders, "Size", 10, 200, frame.Size, "%", value => frame.Size = value);
        SliderRow(FramingSliders, "Horizontal", -640, 640, frame.X, " px", value => frame.X = value);
        SliderRow(FramingSliders, "Vertical", -360, 360, frame.Y, " px", value => frame.Y = value);
    }

    private void ResetFraming(object sender, RoutedEventArgs e)
    {
        if (IsWebcam) settings.Webcam = new Framing();
        else settings.Avatar = new Framing { Size = 90 };
        BuildFramingSliders();
        Changed();
    }

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        settings.Mode = ((RadioButton)sender).Tag.ToString()!;
        ApplyMode();
        StartInputs();
        Changed();
        UpdateVideo();
    }

    private void ApplyMode()
    {
        WebcamPanel.Visibility = IsWebcam ? Visibility.Visible : Visibility.Collapsed;
        AvatarPanel.Visibility = IsWebcam ? Visibility.Collapsed : Visibility.Visible;
        ModeTitle.Text = IsWebcam ? "Webcam" : "Avatar";
        BuildFramingSliders();
        testPose = null;
        UpdateArtworkActions();
        gate.Reset();
        dirty = true;
    }

    private void BackgroundChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BackgroundChoice.SelectedItem is not string value) return;
        settings.Background = value;
        Changed();
    }

    private void DeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || refreshing) return;
        if (sender == CameraChoice && CameraChoice.SelectedItem is Device c) settings.CameraId = c.Id;
        if (sender == MicChoice && MicChoice.SelectedItem is Device m) settings.MicId = m.Id;
        StartInputs();
        Changed();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshDevices();

    private async Task RefreshDevices()
    {
        if (refreshing) return;
        refreshing = true;
        Notice.Text = "Checking devices…";
        var cameras = Task.Run(() => ReadDevices(true));
        var mics = Task.Run(() => ReadDevices(false));
        var (cameraDevices, cError) = await cameras;
        var (micDevices, mError) = await mics;
        if (!IsLoaded) return;
        cameraListError = cError ?? (cameraDevices.Count == 0 ? "No cameras found. Connect one and refresh devices." : null);
        micListError = mError ?? (micDevices.Count == 0 ? "No recording devices found. Connect a microphone and refresh devices." : null);
        if (settings.CameraId == null) settings.CameraId = cameraDevices.FirstOrDefault()?.Id;
        if (settings.CameraId is { } id && !cameraDevices.Any(d => d.Id == id)) cameraDevices.Add(new(id, "Saved camera (unavailable)"));
        micDevices.Insert(0, new("", "Windows default microphone"));
        if (!micDevices.Any(d => d.Id == settings.MicId)) micDevices.Add(new(settings.MicId, "Saved microphone (unavailable)"));
        CameraChoice.ItemsSource = cameraDevices;
        CameraChoice.SelectedItem = cameraDevices.Find(d => d.Id == settings.CameraId);
        CameraChoice.IsEnabled = cError == null && cameraDevices.Count > 0;
        MicChoice.ItemsSource = micDevices;
        MicChoice.SelectedItem = micDevices.Find(d => d.Id == settings.MicId);
        MicChoice.IsEnabled = mError == null && micDevices.Count > 1;
        refreshing = false;
        StartInputs();
        UpdateRegistration();
        Notice.Text = Settings.LoadError ?? "";
    }

    private static (List<Device>, string?) ReadDevices(bool isCamera)
    {
        try { return (InputSession.List(isCamera), null); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return ([], "Camplay’s device component could not load. Open the latest Camplay.exe and try again."); }
        catch (COMException ex)
        { return ([], $"Could not list {(isCamera ? "cameras" : "microphones")} (0x{ex.HResult:X8})."); }
    }

    private void StartInputs()
    {
        if (refreshing) return;
        camera.Start(IsWebcam ? settings.CameraId : null);
        microphone.Start(IsWebcam ? null : settings.MicId);
        gate.Reset();
    }

    private void UpdateVideo()
    {
        var now = Environment.TickCount64;
        var webcam = camera.Sample;
        var mic = microphone.Sample;
        var micLive = mic.Tick != 0 && now - mic.Tick < 550;
        var db = micLive ? mic.Db : -90;
        var activePose = gate.Update(db, now, settings.Talk, settings.Loud, settings.HoldMs);
        var pose = testPose ?? activePose;
        var image = IsWebcam
            ? (now - webcam.Tick < 900 ? webcam.Image : null)
            : (demo ? null : artwork[(int)pose] ?? (pose == Pose.Loud ? artwork[(int)Pose.Talking] : null) ?? artwork[(int)Pose.Idle]);

        if (dirty || image != previousImage || (!IsWebcam && pose != previousPose))
        {
            renderer.Draw(settings, image, pose, demo);
            previousImage = image;
            previousPose = pose;
            pendingFrame = true;
            dirty = false;
        }
        if (output != null)
        {
            try
            {
                if (output.Send(renderer.Pixels, pendingFrame))
                {
                    if (outputError != null) { outputError = null; UpdateRegistration(); }
                    pendingFrame = false;
                    lastSend = now;
                }
                else if (now - lastSend > 1000 && outputError == null)
                {
                    outputError = "Camplay could not send frames. Close other copies and restart Camplay.";
                    UpdateRegistration();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                outputError = $"Camplay could not send frames. ({ex.Message})";
                output.Dispose();
                output = null;
                UpdateRegistration();
            }
        }

        CameraStatus.Text = cameraListError ?? (webcam.Tick > 0 && image == null ? "Camera stopped sending frames. Refresh to reconnect." : webcam.Status);
        MicStatus.Text = micListError ?? (mic.Tick > 0 && !micLive ? "Microphone stopped sending levels. Refresh to reconnect." : mic.Status);
        Level.Value = db;
        LevelText.Text = micLive ? $"{db:0} dBFS" : "—";
        PoseHint.Text = testPose != null ? $"Testing {pose.ToString().ToLowerInvariant()} · select Live to resume" : $"Current pose · {pose.ToString().ToLowerInvariant()}";
        EmptyPanel.Visibility = image == null && (IsWebcam || !demo) ? Visibility.Visible : Visibility.Collapsed;
        EmptyMessage.Text = IsWebcam
            ? settings.CameraId == null ? "Connect a webcam, then refresh devices." : "Waiting for a camera frame."
            : "Add your idle drawing to get started, or try the sample.";
    }

    private void UpdateRegistration()
    {
        var registered = false;
        var installed = false;
        try { (registered, installed) = CameraSetup.Status(); }
        catch (UnauthorizedAccessException) { }
        InstallButton.Content = installingCamera ? "Setting up…" : registered ? "Repair camera" : "Install camera";
        InstallButton.IsEnabled = !installingCamera;
        OutputStatus.Text = outputError != null ? "Video output unavailable" : installed ? "Camplay Virtual Camera" : "Virtual camera setup";
        OutputHint.Text = outputError ?? (installed
            ? "Installed · OBS → Video Capture Device → Camplay Virtual Camera"
            : registered ? "Repair the camera, then reopen OBS to select it." : "Install the camera, then reopen OBS to select it.");
    }

    private async void InstallClicked(object sender, RoutedEventArgs e)
    {
        installingCamera = true;
        UpdateRegistration();
        try
        {
            var code = await CameraSetup.InstallAsync();
            Notice.Text = code == 0 ? "Camera installed. Reopen OBS to refresh the device list." : $"Camera setup failed (0x{code:X8}). Close OBS and try again.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Notice.Text = "Camera installation was canceled."; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Notice.Text = "Could not start camera installation."; }
        finally { installingCamera = false; UpdateRegistration(); }
    }

    private void Changed()
    {
        dirty = true;
        if (!ready) return;
        saveTimer.Stop();
        saveTimer.Start();
    }

    private void SaveSettings()
    {
        saveTimer.Stop();
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice.Text = "Camplay could not save settings."; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        videoTimer.Stop();
        if (ready) SaveSettings();
        camera.Dispose();
        microphone.Dispose();
        output?.Dispose();
    }
}
