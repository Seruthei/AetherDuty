namespace AetherDuty.Duty;

/// <summary>Notices a fight that isn't going anywhere, such as an enemy behind a wall: for a long time nobody loses HP.</summary>
public sealed class FightWatch
{
    public const int Limit = 180_000;
    private long since = -1, seen, hp;

    /// <param name="now">Milliseconds, not counting pauses.</param>
    /// <param name="total">The HP of every enemy around, added up.</param>
    public bool Stuck(long now, long total)
    {
        // Not asked for a while: that's another fight.
        if (since < 0 || now - seen > 5000 || total < hp) since = now;
        (seen, hp) = (now, total);
        return now - since > Limit;
    }

    public void Reset() => since = -1;
}