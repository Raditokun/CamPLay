namespace Camplay;

internal enum Pose { Idle, Talking, Loud }

internal sealed class VoiceGate
{
    private long lastTalk;
    private long lastLoud;

    public void Reset() => lastTalk = lastLoud = long.MinValue / 2;

    public VoiceGate() => Reset();

    public Pose Update(double db, long now, double talk, double loud, int releaseMs)
    {
        const double hysteresis = 3;
        var wasTalking = now - lastTalk <= releaseMs;
        var wasLoud = now - lastLoud <= releaseMs;
        if (db >= talk - (wasTalking ? hysteresis : 0)) lastTalk = now;
        if (db >= loud - (wasLoud ? hysteresis : 0)) lastLoud = now;
        if (now - lastLoud <= releaseMs) return Pose.Loud;
        return now - lastTalk <= releaseMs ? Pose.Talking : Pose.Idle;
    }
}
