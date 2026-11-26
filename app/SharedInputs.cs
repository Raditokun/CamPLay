namespace Camplay;

// The same physical input can feed several tabs without opening the driver twice.
internal sealed class SharedInputs
{
    private readonly Dictionary<(bool Camera, string Id), Channel> channels = [];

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
