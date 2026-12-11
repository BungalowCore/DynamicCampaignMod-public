using DynamicCampaignMod.Core.Data;

internal static class NameTests
{
    // Keys with no name in the game's files read as the key without its nation prefix, in capitals.
    public static void UnnamedKeysAreReadable()
    {
        Assert.True(UnitNames.Readable("wp_upk_23-250") == "UPK 23-250", UnitNames.Readable("wp_upk_23-250"));
        Assert.True(UnitNames.Readable("usn_mk46_air") == "MK46 AIR", UnitNames.Readable("usn_mk46_air"));
        Assert.True(UnitNames.Readable("dummy") == "DUMMY", "no prefix: kept whole");
        Assert.True(UnitNames.Readable("longprefix_x") == "LONGPREFIX X", "not a nation prefix: kept");
        Assert.True(UnitNames.Readable("usn_") == "USN", "a trailing underscore keeps the key");
        Assert.True(UnitNames.Readable(null) == "", "nothing: empty");
    }

    // Countdowns in campaign time, minutes rounded up.
    public static void CountdownsReadWell()
    {
        var now = new System.DateTime(1985, 6, 1, 12, 0, 0);
        Assert.True(Durations.Countdown(now, now) == "now", "due: now");
        Assert.True(Durations.Countdown(now.AddSeconds(30), now) == "under a minute", "30 s");
        Assert.True(Durations.Countdown(now.AddMinutes(59.5), now) == "1 h 00 min", Durations.Countdown(now.AddMinutes(59.5), now));
        Assert.True(Durations.Countdown(now.AddMinutes(60), now) == "1 h 00 min", "an hour");
        Assert.True(Durations.Countdown(now.AddMinutes(12), now) == "12 min", "12 min");
        Assert.True(Durations.Countdown(now.AddMinutes(125), now) == "2 h 05 min", "2 h 05");
        Assert.True(Durations.ReadyIn(now.AddMinutes(-5), now) == "ready now" && Durations.ReadyIn(now.AddMinutes(12), now) == "ready in 12 min", "ready in");
    }
}
