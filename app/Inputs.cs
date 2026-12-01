using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Camplay;

internal sealed record Device(string Id, string Name);
internal readonly record struct InputSample(BitmapSource? Image, double Db, long Tick, string Status, long Frame = 0);

internal sealed class InputSession(bool camera) : IDisposable
{
    private static readonly InputSample Stopped = new(null, -90, 0, "");
    private CancellationTokenSource? cancel;
    private Task worker = Task.CompletedTask;
    private readonly object sync = new();
    private InputSample sample = Stopped;
    private byte[]? latestPixels;
    private int width;
    private int height;
    private long frame;
    private long displayedFrame;
    private WriteableBitmap? cameraImage;

    // Only the UI thread uses the bitmap. Capture writes the other buffer
    // while the UI copies the latest complete frame into this shared bitmap.
    public InputSample Sample
    {
        get
        {
            lock (sync)
            {
                if (sample.Frame == 0 || latestPixels == null) return sample;
                if (displayedFrame != sample.Frame)
                {
                    cameraImage ??= new(width, height, 96, 96, PixelFormats.Bgr32, null);
                    cameraImage.WritePixels(new Int32Rect(0, 0, width, height), latestPixels, width * 4, 0);
                    displayedFrame = sample.Frame;
                }
                return sample with { Image = cameraImage };
            }
        }
    }

    public void Start(string? id)
    {
        var previous = cancel;
        previous?.Cancel();
        lock (sync)
        {
            sample = id == null ? Stopped : Stopped with { Status = "Connecting…" };
            latestPixels = null;
            cameraImage = null;
        }
        var previousWorker = worker;
        cancel = id == null ? null : new CancellationTokenSource();
        var token = cancel?.Token ?? new CancellationToken(canceled: true);
        worker = previousWorker.ContinueWith(_ =>
        {
            previous?.Dispose();
            if (id == null || token.IsCancellationRequested) return;
            Run(id, token);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    public void Dispose() => Start(null);

    private void Publish(CancellationToken token, InputSample value)
    {
        lock (sync)
            if (!token.IsCancellationRequested) sample = value;
    }

    private void Run(string id, CancellationToken token)
    {
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (camera)
            {
                Check(OpenCamera(id, out handle, out var w, out var h));
                var pixels = new byte[checked(w * h * 4)];
                var spare = new byte[pixels.Length];
                while (!token.IsCancellationRequested)
                {
                    var hr = ReadCamera(handle, pixels, pixels.Length);
                    Check(hr);
                    if (hr != 0) { token.WaitHandle.WaitOne(10); continue; }
                    lock (sync)
                    {
                        if (token.IsCancellationRequested) break;
                        var written = pixels;
                        pixels = latestPixels ?? spare;
                        latestPixels = written;
                        width = w;
                        height = h;
                        sample = new(null, -90, Environment.TickCount64, "Camera live", ++frame);
                    }
                }
            }
            else
            {
                Check(OpenMic(id, out handle));
                while (!token.IsCancellationRequested)
                {
                    var hr = ReadMic(handle, out var db);
                    Check(hr);
                    if (hr == 0) Publish(token, new(null, db, Environment.TickCount64, "Microphone live"));
                    token.WaitHandle.WaitOne(20);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            var kind = camera ? "Camera" : "Microphone";
            lock (sync)
            {
                if (!token.IsCancellationRequested)
                {
                    latestPixels = null;
                    cameraImage = null;
                    sample = Stopped with { Status = $"{kind} unavailable (0x{ex.HResult:X8}). Check the device and Windows permissions, then refresh." };
                }
            }
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                if (camera) CloseCamera(handle);
                else CloseMic(handle);
            }
        }
    }

    private static void Check(int hr)
    {
        if (hr < 0) throw new COMException("Windows media device error", hr);
    }

    private const string Library = "CamplayInputs.dll";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate void OnDevice([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string name);

    public static List<Device> List(bool camera)
    {
        var devices = new List<Device>();
        OnDevice callback = (id, name) => devices.Add(new(id, name));
        Check(camera ? ListCameras(callback) : ListMics(callback));
        return devices;
    }

    [DllImport(Library, ExactSpelling = true)] private static extern int ListCameras(OnDevice callback);
    [DllImport(Library, ExactSpelling = true)] private static extern int ListMics(OnDevice callback);
    [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int OpenCamera(string id, out IntPtr handle, out int width, out int height);
    [DllImport(Library, ExactSpelling = true)] private static extern int ReadCamera(IntPtr handle, [Out] byte[] pixels, int size);
    [DllImport(Library, ExactSpelling = true)] private static extern void CloseCamera(IntPtr handle);
    [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int OpenMic(string id, out IntPtr handle);
    [DllImport(Library, ExactSpelling = true)] private static extern int ReadMic(IntPtr handle, out float db);
    [DllImport(Library, ExactSpelling = true)] private static extern void CloseMic(IntPtr handle);
}
