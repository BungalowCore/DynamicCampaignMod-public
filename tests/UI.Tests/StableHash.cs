// ((Rework Q1.4) The UI tests' picture stand-ins leave some classes with no picture or no reference entry, the same ones every run:
// string.GetHashCode is randomized per process, which made a test that looks for a row with Ref pass or fail by chance.)
internal static class StableHash
{
    public static int Of(string text)
    {
        int n = 0;
        foreach (char c in text)
            n = (n * 31 + c) & 0x7FFFFFF;
        return n;
    }
}
