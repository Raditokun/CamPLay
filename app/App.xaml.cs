using System.IO;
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
            Shutdown(CameraSetup.RunElevated(e.Args[0] == CameraSetup.RemoveArgument));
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

    private void PublishTestPattern()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        FrameOutput output;
        try { output = new FrameOutput(); }
        catch { Shutdown(2); return; }
        var pixels = new byte[FrameOutput.Bytes];
        var renderer = new Renderer();
        var settings = new Settings { Avatar = new Framing() };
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
            }
            if (output.Send(renderer.Pixels, phase != next)) phase = next;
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
