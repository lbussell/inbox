namespace Inbox.UI.Shared;

internal static class WheelDistance
{
    // Three Windows scroll lines move about one notification. Keep partial
    // notches proportional and never skip a viewport with a single notch.
    public static double Calculate(int delta, uint lines, double viewportHeight)
    {
        const double unitsPerNotch = 120;
        const double lineHeight = 40;
        var perNotch = lines == uint.MaxValue ? viewportHeight : Math.Min(viewportHeight, lines * lineHeight);
        return -delta / unitsPerNotch * perNotch;
    }
}
