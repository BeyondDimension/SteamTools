namespace BD.WTTS;

/// <summary>Delay recycled Steam covers while the same viewport keeps moving.</summary>
internal struct SteamCoverScrollDelay
{
    const int NormalPause = 145;
    const int MaxPause = 245;
    long? lastMoved;
    long? lastJump;
    long resumeAt;

    internal void Moved(long now, bool large)
    {
        if (large)
        {
            // Page jumps can repeat just outside the normal pause. Allow a little
            // scheduling jitter, but never keep extending the delay after a stop.
            var pause = lastJump is { } jump && now - jump <= MaxPause
                ? Math.Clamp(now - jump + 40, NormalPause, MaxPause)
                : NormalPause;
            resumeAt = Math.Max(resumeAt, now + pause);
            lastJump = now;
        }
        else if (lastMoved is { } last && now - last < NormalPause)
        {
            resumeAt = Math.Max(resumeAt, now + NormalPause);
        }
        lastMoved = now;
    }

    internal readonly long Remaining(long now) => Math.Max(0, resumeAt - now);
}
