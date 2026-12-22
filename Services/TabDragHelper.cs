namespace RemoteDesktops.Services;

/// <summary>
/// Pure geometry and index helpers for tab reordering, tear-off detection, and re-docking.
/// All coordinates are expected in the same unit system (e.g., physical screen pixels).
/// </summary>
public static class TabDragHelper
{
    public static bool ShouldTearOff(
        double cursorX,
        double cursorY,
        double stripLeft,
        double stripTop,
        double stripRight,
        double stripBottom,
        double threshold = 36.0)
    {
        return cursorY < stripTop - threshold
            || cursorY > stripBottom + threshold
            || cursorX < stripLeft - threshold
            || cursorX > stripRight + threshold;
    }

    public static bool IsInsideDockZone(
        double cursorX,
        double cursorY,
        double stripLeft,
        double stripTop,
        double stripRight,
        double stripBottom,
        double margin = 24.0)
    {
        return cursorX >= stripLeft - margin
            && cursorX <= stripRight + margin
            && cursorY >= stripTop - margin
            && cursorY <= stripBottom + margin;
    }

    /// <summary>
    /// Computes the target tab insertion index while keeping <paramref name="pinnedPrefixCount"/>
    /// leading tabs (such as the Connections manager tab) permanently pinned in place.
    /// </summary>
    public static int ComputeInsertIndex(
        double cursorX,
        IReadOnlyList<(double Left, double Right)> sessionTabBounds,
        int pinnedPrefixCount = 1)
    {
        for (int i = 0; i < sessionTabBounds.Count; i++)
        {
            double midpoint = (sessionTabBounds[i].Left + sessionTabBounds[i].Right) / 2.0;
            if (cursorX < midpoint)
                return pinnedPrefixCount + i;
        }

        return pinnedPrefixCount + sessionTabBounds.Count;
    }
}
