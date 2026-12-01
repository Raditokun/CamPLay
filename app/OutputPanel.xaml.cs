using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Camplay;

public partial class OutputPanel : UserControl, IDisposable
{
    private static readonly InputSample NoInput = new(null, -90, 0, "");
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan EditorInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMilliseconds(250);
    private readonly MainWindow host;
    private readonly Settings settings;
    internal OutputTab Tab { get; }
    private readonly Renderer renderer = new();
    private SharedInputs.Lease? camera;
    private SharedInputs.Lease? microphone;
    private readonly VoiceGate gate = new();
    private readonly BitmapSource?[] artwork = new BitmapSource?[StarterCount];
    private readonly TextBlock[] starterTitles = new TextBlock[StarterCount];
    private readonly TextBlock[] artworkLabels = new TextBlock[StarterCount];
    private readonly Image[] thumbnails = new Image[StarterCount];
    private readonly Button[] editButtons = new Button[StarterCount];
    private readonly Button[] testButtons = new Button[StarterCount];
    private readonly Button[] clearButtons = new Button[StarterCount];
    private readonly DispatcherTimer videoTimer = new(DispatcherPriority.Background) { Interval = FrameInterval };
    private FrameOutput? output;
    private WriteableBitmap? previewBitmap;
    private BitmapSource? previousImage;
    private long previousCameraFrame;
    private Pose previousPose;
    private int? testArtwork;
    private bool demo;
    private bool dirty = true;
    private bool pendingFrame = true;
    private bool ready;
    private bool refreshing;
    private bool artworkLoaded;
    private bool disposed;
    private bool editorVisible;
    private string? cameraListError;
    private string? micListError;
    private string? outputError;
    private long lastSend;
    private long lastEditorUpdate;
    private double? editorLevel;
    private int? editorArtwork;
    private bool editorDemo;
    private bool editorTesting;

    internal OutputPanel(MainWindow host, OutputTab tab)
    {
        this.host = host;
        Tab = tab;
        settings = tab.Settings;
        InitializeComponent();
        // WPF shares named radio groups across the entire window.
        WebcamMode.GroupName = AvatarMode.GroupName = $"Mode-{tab.Id:N}";
        DeviceHeading.Text = $"OBS device · {Tab.DeviceName}";
    }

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
        BuildArtworkRows();
        SliderRow(WebcamSliders, "Opacity", 0, 100, settings.Opacity, "%", value => settings.Opacity = value);
        SliderRow(WebcamSliders, "Brightness", -60, 60, settings.Brightness, "%", value => settings.Brightness = value);
        SliderRow(WebcamSliders, "Contrast", 25, 200, settings.Contrast, "%", value => settings.Contrast = value);
        SliderRow(WebcamSliders, "Saturation", 0, 200, settings.Saturation, "%", value => settings.Saturation = value);
        BuildVoiceSliders();
        try { output = new FrameOutput(Tab.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        { outputError = $"Shared video could not start. Restart Camplay. ({ex.Message})"; }
        UpdateRegistration();
        ApplyMode();
        Notice.Text = OutputWorkspace.LoadError ?? "";
        videoTimer.Tick += (_, _) => UpdateVideo();
        ready = true;
        videoTimer.Start();
        await RefreshDevices();
    }

    private void BuildArtworkRows()
    {
        for (var i = 0; i < artwork.Length; i++)
        {
            var index = i;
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
            starterTitles[i] = new TextBlock { Text = settings.StarterName(i), FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            details.Children.Add(starterTitles[i]);
            artworkLabels[i] = new TextBlock { Style = (Style)FindResource("Quiet"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            details.Children.Add(artworkLabels[i]);
            Grid.SetColumn(details, 1);
            row.Children.Add(details);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            editButtons[i] = new Button { Content = "Edit", Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(7, 4, 7, 4) };
            editButtons[i].Click += (_, _) => EditStarterArtwork(index);
            actions.Children.Add(editButtons[i]);
            testButtons[i] = new Button { Content = "Test", Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(7, 4, 7, 4) };
            testButtons[i].Click += (_, _) => TestArtwork(index);
            actions.Children.Add(testButtons[i]);
            clearButtons[i] = new Button { Content = "×", Padding = new Thickness(7, 4, 7, 4) };
            clearButtons[i].Click += (_, _) => { SetStarterImage(index, null, null); RefreshVoiceRules(); UpdateArtworkActions(); Changed(); };
            actions.Children.Add(clearButtons[i]);
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            PoseRows.Children.Add(row);
        }
        UpdateArtworkActions();
    }

    private void EditStarterArtwork(int index)
    {
        var pose = (Pose)index;
        var starter = new StarterEdit(settings.StarterName(index), settings.Images[index], pose);
        if (pose == Pose.Talking)
            starter = starter with { Threshold = settings.Talk, Minimum = Settings.MinTalk, Maximum = Settings.MaxLoud - Settings.ThresholdGap };
        if (pose == Pose.Loud)
            starter = starter with { Threshold = settings.Loud, Minimum = settings.Talk + Settings.ThresholdGap, Maximum = Settings.MaxLoud };
        var editor = new ArtworkEditor(host, null, artwork[index], starter: starter);
        editingArtwork = true;
        manual.Reset();
        UpdateArtworkListening();
        try
        {
            if (editor.ShowDialog() != true || editor.StarterResult is not { } result) return;
            settings.StarterNames[index] = result.Name;
            SetStarterImage(index, result.Path, editor.Artwork);
            if (pose == Pose.Talking)
            {
                settings.Talk = result.Threshold;
                settings.Loud = Math.Max(settings.Loud, settings.Talk + Settings.ThresholdGap);
            }
            else if (pose == Pose.Loud) settings.Loud = result.Threshold;
            demo = false;
            BuildVoiceSliders();
            RefreshArtworkTriggers();
            UpdateArtworkActions();
            Changed();
        }
        finally
        {
            editingArtwork = false;
            UpdateArtworkListening();
        }
    }

    private void SetStarterImage(int index, string? path, BitmapSource? image)
    {
        settings.Images[index] = path;
        artwork[index] = image;
        thumbnails[index].Source = ArtworkImage.Thumbnail(image);
        artworkLabels[index].Text = path == null ? "No image" : image == null ? "Unavailable · edit to browse" : Path.GetFileName(path);
        artworkLabels[index].ToolTip = path;
    }

    private void UpdateArtworkActions()
    {
        SampleButton.Content = demo ? "Stop sample" : "Try sample";
        if (testArtwork is int test && test < StarterCount && !demo && artwork[test] == null)
            testArtwork = null;
        for (var i = 0; i < artwork.Length; i++)
        {
            var name = settings.StarterName(i);
            starterTitles[i].Text = name;
            AutomationProperties.SetName(editButtons[i], $"Edit {name}");
            AutomationProperties.SetName(testButtons[i], $"Test {name}");
            var clearName = $"Clear {name} image";
            clearButtons[i].ToolTip = clearName;
            AutomationProperties.SetName(clearButtons[i], clearName);
            testButtons[i].IsEnabled = demo || artwork[i] != null;
            testButtons[i].Content = testArtwork == i ? "Live" : "Test";
            clearButtons[i].IsEnabled = settings.Images[i] != null;
        }
        for (var i = 0; i < customTestButtons.Count; i++)
        {
            customTestButtons[i].IsEnabled = customArtwork[i] != null;
            customTestButtons[i].Content = testArtwork == StarterCount + i ? "Live" : "Test";
        }
    }

    private void ToggleSample(object sender, RoutedEventArgs e)
    {
        demo = !demo;
        testArtwork = null;
        RefreshArtworkTriggers();
        UpdateArtworkActions();
        InvalidateVideo();
    }

    private void BuildVoiceSliders()
    {
        VoiceSliders.Children.Clear();
        Slider? loudSlider = null;
        SliderRow(VoiceSliders, $"{settings.StarterName((int)Pose.Talking)} threshold", Settings.MinTalk, Settings.MaxLoud - Settings.ThresholdGap, settings.Talk, " dB", value =>
        {
            settings.Talk = value;
            if (loudSlider != null) loudSlider.Minimum = value + Settings.ThresholdGap;
            RefreshVoiceRules();
        });
        loudSlider = SliderRow(VoiceSliders, $"{settings.StarterName((int)Pose.Loud)} threshold", settings.Talk + Settings.ThresholdGap, Settings.MaxLoud, settings.Loud, " dB", value =>
        {
            settings.Loud = value;
            RefreshVoiceRules();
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
        if (!IsWebcam) renderer.ReleaseCamera();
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
        testArtwork = null;
        if (IsWebcam && artworkLoaded)
        {
            Array.Clear(artwork);
            foreach (var thumbnail in thumbnails) thumbnail.Source = null;
            customArtwork.Clear();
            customTestButtons.Clear();
            CustomArtworkRows.Children.Clear();
            artworkLoaded = false;
        }
        else if (!IsWebcam && !artworkLoaded)
        {
            for (var i = 0; i < artwork.Length; i++) SetStarterImage(i, settings.Images[i], ArtworkImage.Read(settings.Images[i]));
            customArtwork.AddRange(settings.CustomArtwork.Select(rule => ArtworkImage.Read(rule.ImagePath)));
            BuildCustomArtworkRows();
            artworkLoaded = true;
        }
        UpdateArtworkActions();
        RefreshArtworkTriggers();
        InvalidateVideo();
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

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshDevices(reconnect: true);

    private async Task RefreshDevices(bool reconnect = false)
    {
        if (refreshing) return;
        refreshing = true;
        Notice.Text = "Checking devices…";
        var (cameras, mics) = host.Inputs.ListDevices(reconnect);
        var (listedCameras, cError) = await cameras;
        var (listedMics, mError) = await mics;
        if (disposed) return;
        var cameraDevices = new List<Device>(listedCameras);
        var micDevices = new List<Device>(listedMics);
        cameraListError = cError ?? (cameraDevices.Count == 0 ? "No cameras found. Connect one and refresh devices." : null);
        micListError = mError ?? (micDevices.Count == 0 ? "No recording devices found. Connect a microphone and refresh devices." : null);
        if (settings.CameraId == null && cameraDevices.FirstOrDefault() is { } firstCamera)
        {
            settings.CameraId = firstCamera.Id;
            host.ScheduleSave();
        }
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
        StartInputs(reconnect);
        UpdateRegistration();
        Notice.Text = OutputWorkspace.LoadError ?? "";
    }

    private void StartInputs(bool reconnect = false)
    {
        if (refreshing) return;
        SetInput(ref camera, true, IsWebcam ? settings.CameraId : null, reconnect);
        SyncMicrophone(reconnect);
        gate.Reset();
        InvalidateVideo();
    }

    private void SyncMicrophone(bool reconnect = false)
    {
        if (!ready || refreshing || disposed) return;
        var id = !IsWebcam && (editorVisible || gate.HasRules) ? settings.MicId : null;
        SetInput(ref microphone, false, id, reconnect);
    }

    private void SetInput(ref SharedInputs.Lease? input, bool isCamera, string? id, bool reconnect)
    {
        if (input?.Id == id)
        {
            if (reconnect) input?.Reconnect();
            return;
        }
        input?.Dispose();
        input = id == null ? null : host.Inputs.Acquire(isCamera, id);
    }

    private void UpdateVideo()
    {
        var now = Environment.TickCount64;
        var webcam = IsWebcam ? camera?.Sample ?? NoInput : NoInput;
        var mic = IsWebcam ? NoInput : microphone?.Sample ?? NoInput;
        var micLive = mic.Tick != 0 && now - mic.Tick < 550;
        var db = micLive ? mic.Db : -90;
        var activeVoice = !IsWebcam && gate.HasRules ? gate.Update(db, now, settings.HoldMs) : (int)Pose.Idle;
        var activeManual = WantsArtworkInput ? manual.Active(ArtworkInput.Modifiers()) : null;
        var artworkId = testArtwork ?? activeManual ?? activeVoice;
        var pose = artworkId < StarterCount ? (Pose)artworkId : Pose.Idle;
        var image = IsWebcam
            ? (now - webcam.Tick < 900 ? webcam.Image : null)
            : demo ? null : artworkId < StarterCount ? artwork[artworkId] : customArtwork[artworkId - StarterCount];

        if (dirty || image != previousImage || (IsWebcam ? webcam.Frame != previousCameraFrame : demo && pose != previousPose))
        {
            renderer.Draw(settings, image, pose, demo);
            previousImage = image;
            previousCameraFrame = webcam.Frame;
            previousPose = pose;
            if (editorVisible) Preview.Source = renderer.UpdatePreview(ref previewBitmap);
            pendingFrame = true;
            dirty = false;
        }
        if (output != null && (pendingFrame || now - lastSend >= (long)HeartbeatInterval.TotalMilliseconds))
        {
            try
            {
                if (output.Send(renderer, pendingFrame))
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

        if (editorVisible && now - lastEditorUpdate >= (long)EditorInterval.TotalMilliseconds)
        {
            lastEditorUpdate = now;
            UpdateEditor(webcam, mic, micLive, db, artworkId, pose, image);
        }

        var needsFrames = camera != null || (!IsWebcam && gate.HasRules && microphone != null) ||
            WantsArtworkInput || (output != null && pendingFrame);
        var interval = needsFrames ? FrameInterval : editorVisible ? EditorInterval : HeartbeatInterval;
        if (videoTimer.Interval != interval) videoTimer.Interval = interval;
    }

    internal void SetEditorVisible(bool visible)
    {
        if (editorVisible == visible) return;
        editorVisible = visible;
        Preview.Source = visible ? renderer.UpdatePreview(ref previewBitmap) : null;
        if (!visible) previewBitmap = null;
        SyncMicrophone();
        if (!visible) return;
        lastEditorUpdate = -1000;
        editorArtwork = null;
        videoTimer.Interval = FrameInterval;
    }

    private void UpdateEditor(InputSample webcam, InputSample mic, bool micLive, double db, int artworkId, Pose pose, BitmapSource? image)
    {
        if (IsWebcam)
            CameraStatus.Text = cameraListError ?? (webcam.Tick > 0 && image == null ? "Camera stopped sending frames. Refresh to reconnect." : webcam.Status);
        else
        {
            MicStatus.Text = micListError ?? (mic.Tick > 0 && !micLive ? "Microphone stopped sending levels. Refresh to reconnect." : mic.Status);
            Level.Value = db;
            double? level = micLive ? Math.Round(db, MidpointRounding.AwayFromZero) : null;
            if (LevelText.Text.Length == 0 || editorLevel != level)
            {
                editorLevel = level;
                LevelText.Text = level is double value ? $"{value:0} dBFS" : "—";
            }
            var testing = testArtwork != null;
            if (editorArtwork != artworkId || editorDemo != demo || editorTesting != testing)
            {
                editorArtwork = artworkId;
                editorDemo = demo;
                editorTesting = testing;
                var poseName = artworkId < StarterCount ? (demo ? pose.ToString() : settings.StarterName(artworkId)) : settings.CustomArtwork[artworkId - StarterCount].Name;
                PoseHint.Text = testing ? $"Testing {poseName} · select Live to resume" : $"Current pose · {poseName}";
            }
        }
        EmptyPanel.Visibility = image == null && (IsWebcam || !demo) ? Visibility.Visible : Visibility.Collapsed;
        EmptyMessage.Text = IsWebcam
            ? settings.CameraId == null ? "Connect a webcam, then refresh devices." : "Waiting for a camera frame."
            : "Add your idle drawing to get started, or try the sample.";
    }

    internal void UpdateRegistration()
    {
        var registered = false;
        var installed = false;
        try { (registered, installed) = CameraSetup.Status(Tab.Id); }
        catch (UnauthorizedAccessException) { }
        InstallButton.Content = host.Installing(Tab.Id) ? "Setting up…" : registered ? "Repair camera" : "Install camera";
        InstallButton.IsEnabled = !host.CameraSetupBusy;
        OutputStatus.Text = outputError != null ? "Video output unavailable" : installed ? Tab.DeviceName : "Virtual camera setup";
        OutputHint.Text = outputError ?? (installed
            ? $"Installed · OBS → Video Capture Device → {Tab.DeviceName}"
            : registered ? "Repair the camera, then reopen OBS to select it." : "Install the camera, then reopen OBS to select it.");
    }

    private async void InstallClicked(object sender, RoutedEventArgs e) => await host.ChangeCameraAsync(this);

    internal void SetNotice(string message) => Notice.Text = message;

    private void Changed()
    {
        InvalidateVideo();
        if (ready) host.ScheduleSave();
    }

    private void InvalidateVideo()
    {
        dirty = true;
        editorArtwork = null;
        lastEditorUpdate = -1000;
        if (videoTimer.Interval != FrameInterval) videoTimer.Interval = FrameInterval;
    }

    public void Dispose()
    {
        disposed = true;
        videoTimer.Stop();
        Preview.Source = null;
        previewBitmap = null;
        camera?.Dispose();
        microphone?.Dispose();
        output?.Dispose();
    }
}
