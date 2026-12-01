using System.Runtime.InteropServices;

namespace Camplay;

// The same physical input can feed several tabs without opening the driver twice.
internal sealed class SharedInputs
{
    private readonly Dictionary<(bool Camera, string Id), Channel> channels = [];
    private Task<(List<Device>, string?)>? cameras;
    private Task<(List<Device>, string?)>? microphones;

    public (Task<(List<Device>, string?)> Cameras, Task<(List<Device>, string?)> Microphones) ListDevices(bool refresh)
    {
        if (cameras == null || refresh) cameras = Task.Run(() => ReadDevices(true));
        if (microphones == null || refresh) microphones = Task.Run(() => ReadDevices(false));
        return (cameras, microphones);
    }

    private static (List<Device>, string?) ReadDevices(bool isCamera)
    {
        try { return (InputSession.List(isCamera), null); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return ([], "Camplay’s device component could not load. Open the latest Camplay.exe and try again."); }
        catch (COMException ex)
        { return ([], $"Could not list {(isCamera ? "cameras" : "microphones")} (0x{ex.HResult:X8})."); }
    }

    public Lease Acquire(bool camera, string id)
    {
        if (!channels.TryGetValue((camera, id), out var channel))
        {
            channel = new(camera, id);
            channels.Add((camera, id), channel);
        }
        return new Lease(channel);
    }

    internal sealed class Channel(bool camera, string id)
    {
        public InputSession Session { get; } = new(camera);
        public string Id { get; } = id;
        public int Count { get; set; }
    }

    internal sealed class Lease : IDisposable
    {
        private Channel? channel;
        public Lease(Channel channel)
        {
            this.channel = channel;
            if (channel.Count++ == 0) Reconnect();
        }

        public string? Id => channel?.Id;
        public InputSample? Sample => channel?.Session.Sample;
        public void Reconnect() { if (channel is { } value) value.Session.Start(value.Id); }
        public void Dispose()
        {
            if (channel is { } value && --value.Count == 0) value.Session.Start(null);
            channel = null;
        }
    }
}
