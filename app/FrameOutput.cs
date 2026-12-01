using System.IO.MemoryMappedFiles;

namespace Camplay;

internal sealed class FrameOutput : IDisposable
{
    public const int Width = 1280;
    public const int Height = 720;
    public const int Stride = Width * 4;
    public const int Bytes = Stride * Height;
    private const long Signature = 0x3159414C504D4143;
    private readonly Mutex gate;
    private readonly MemoryMappedFile map;
    private readonly MemoryMappedViewAccessor view;

    public FrameOutput(Guid? outputId = null)
    {
        var token = outputId == null || outputId == OutputTab.FirstId ? "f4a87aa9" : outputId.Value.ToString("N");
        gate = new Mutex(false, $@"Local\Camplay.{token}.frame-lock.v1");
        try
        {
            map = MemoryMappedFile.CreateOrOpen($@"Local\Camplay.{token}.frames.v1", Bytes + 16);
            try { view = map.CreateViewAccessor(0, Bytes + 16); }
            catch { map.Dispose(); throw; }
        }
        catch { gate.Dispose(); throw; }
    }

    public unsafe bool Send(Renderer renderer, bool changed)
    {
        var abandoned = false;
        try { if (!gate.WaitOne(4)) return false; }
        catch (AbandonedMutexException) { abandoned = true; }
        try
        {
            if (changed || abandoned)
            {
                view.Write(0, 0L);
                byte* address = null;
                var handle = view.SafeMemoryMappedViewHandle;
                handle.AcquirePointer(ref address);
                try { renderer.CopyPixels((IntPtr)(address + view.PointerOffset + 16)); }
                finally { handle.ReleasePointer(); }
                view.Write(0, Signature);
            }
            view.Write(8, Environment.TickCount64);
            return true;
        }
        finally { gate.ReleaseMutex(); }
    }

    public void Dispose()
    {
        var owns = false;
        try
        {
            try { owns = gate.WaitOne(50); }
            catch (AbandonedMutexException) { owns = true; }
            if (owns) view.Write(0, 0L);
        }
        finally
        {
            if (owns) gate.ReleaseMutex();
            view.Dispose();
            map.Dispose();
            gate.Dispose();
        }
    }
}
