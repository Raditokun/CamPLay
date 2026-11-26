using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Camplay;

public partial class App : Application
{
    private Mutex? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [CameraSetup.InstallArgument] or [CameraSetup.RemoveArgument])
        {
            var remove = e.Args[0] == CameraSetup.RemoveArgument;
            Shutdown(CameraSetup.RunElevated(remove, OutputTab.FirstId, 1, all: remove));
            return;
        }
        if (e.Args is [CameraSetup.InstallArgument or CameraSetup.RemoveArgument, var value, var count] &&
            Guid.TryParse(value, out var id) && int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            Shutdown(CameraSetup.RunElevated(e.Args[0] == CameraSetup.RemoveArgument, id, number));
            return;
        }
        if (e.Args is [CameraSetup.InstallUserArgument or CameraSetup.RemoveUserArgument, var userValue, var userCount] &&
            Guid.TryParse(userValue, out var userId) && int.TryParse(userCount, NumberStyles.None, CultureInfo.InvariantCulture, out var userNumber))
        {
            Shutdown(CameraSetup.RunUser(e.Args[0] == CameraSetup.RemoveUserArgument, userId, userNumber));
            return;
        }
        if (e.Args is [CameraSetup.UninstallArgument])
        {
            Shutdown(CameraSetup.Uninstall());
            return;
        }
        if (e.Args is ["--device-report", var report])
        {
            Shutdown(WriteDeviceReport(report));
            return;
        }
        instance = new Mutex(true, @"Local\Camplay.f4a87aa9.application.v1", out var first);
        if (!first)
        {
            instance.Dispose();
            instance = null;
            if (!e.Args.Contains("--camera-test")) MessageBox.Show("Camplay is already open.", "Camplay");
            Shutdown(1);
            return;
        }

        if (e.Args.Contains("--camera-test")) { PublishTestPattern(); return; }
        if (e.Args is ["--outputs-test", var output] && Guid.TryParse(output, out var extra) &&
            OutputTab.IsOutputId(extra) && extra != OutputTab.FirstId)
        {
            PublishTestPattern(extra);
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private static int WriteDeviceReport(string path)
    {
        try
        {
            var devices = new
            {
                Cameras = InputSession.List(true).Select(d => d.Name).ToArray(),
                Microphones = InputSession.List(false).Select(d => d.Name).ToArray(),
                VirtualCameraInstalled = CameraSetup.Status().IsInstalled
            };
            File.WriteAllText(path, JsonSerializer.Serialize(devices));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return ex.HResult;
        }
    }

    private void PublishTestPattern(Guid? extra = null)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        FrameOutput output;
        try { output = new FrameOutput(); }
        catch { Shutdown(2); return; }
        FrameOutput? second = null;
        try { if (extra != null) second = new FrameOutput(extra); }
        catch { output.Dispose(); Shutdown(2); return; }
        var pixels = new byte[FrameOutput.Bytes];
        var renderer = new Renderer();
        var settings = new Settings { Avatar = new Framing() };
        var cameraPixels = new byte[FrameOutput.Bytes];
        var start = Environment.TickCount64;
        var phase = -1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var age = Environment.TickCount64 - start;
            if (age >= 5000)
            {
                timer.Stop();
                output.Dispose();
                second?.Dispose();
                Shutdown();
                return;
            }
            var next = (age / 1000) % 2 == 0 ? 0 : 1;
            if (phase != next)
            {
                Array.Fill(pixels, next == 0 ? (byte)25 : (byte)80, 0, pixels.Length / 2);
                Array.Fill(pixels, next == 0 ? (byte)195 : (byte)235, pixels.Length / 2, pixels.Length / 2);
                var image = BitmapSource.Create(FrameOutput.Width, FrameOutput.Height, 96, 96,
                    PixelFormats.Bgr32, null, pixels, FrameOutput.Stride);
                settings.Mode = next == 0 ? "Webcam" : "Avatar";
                renderer.Draw(settings, image, Pose.Idle, false);
                if (second != null)
                {
                    Buffer.BlockCopy(renderer.Pixels, 0, cameraPixels, 0, cameraPixels.Length);
                    Array.Fill(pixels, next == 0 ? (byte)55 : (byte)115, 0, pixels.Length / 2);
                    Array.Fill(pixels, next == 0 ? (byte)145 : (byte)210, pixels.Length / 2, pixels.Length / 2);
                    image = BitmapSource.Create(FrameOutput.Width, FrameOutput.Height, 96, 96,
                        PixelFormats.Bgr32, null, pixels, FrameOutput.Stride);
                    renderer.Draw(settings, image, Pose.Idle, false);
                }
            }
            var firstSent = output.Send(second == null ? renderer.Pixels : cameraPixels, phase != next);
            var secondSent = second?.Send(renderer.Pixels, phase != next) ?? true;
            if (firstSent && secondSent) phase = next;
        };
        timer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
