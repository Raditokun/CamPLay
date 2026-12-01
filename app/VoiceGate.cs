namespace Camplay;

internal enum Pose { Idle, Talking, Loud }
internal readonly record struct VoiceArtwork(int Index, double Threshold);

internal sealed class VoiceGate
{
    private VoiceArtwork[] rules = [];
    private long[] lastReached = [];
    public bool HasRules => rules.Length != 0;

    public void Configure(IEnumerable<VoiceArtwork> items)
    {
        // The caller supplies the preferred order for equal thresholds.
        rules = items.OrderByDescending(rule => rule.Threshold).ToArray();
        lastReached = new long[rules.Length];
        Reset();
    }

    public void Reset() => Array.Fill(lastReached, long.MinValue / 2);

    public int Update(double db, long now, int releaseMs)
    {
        const int idle = (int)Pose.Idle;
        var active = idle;
        for (var i = 0; i < rules.Length; i++)
        {
            var alreadyActive = now - lastReached[i] <= releaseMs;
            if (db >= rules[i].Threshold - (alreadyActive ? 3 : 0)) lastReached[i] = now;
            if (active == idle && now - lastReached[i] <= releaseMs) active = rules[i].Index;
        }
        return active;
    }
}
