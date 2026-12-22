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

    /// <summary>
    /// Checks whether the cursor is inside the dock zone for the main window, extending upward to
    /// the window's top edge so dragging over the title bar (including y = 0 when maximized) works.
    /// </summary>
    public static bool IsInsideWindowDockZone(
        double cursorX,
        double cursorY,
        double windowTop,
        double stripLeft,
        double stripTop,
        double stripRight,
        double stripBottom,
        double horizontalMargin = 24.0,
        double topMargin = 24.0,
        double bottomMargin = 36.0)
    {
        double topBound = Math.Min(windowTop, stripTop - topMargin);
        return cursorX >= stripLeft - horizontalMargin
            && cursorX <= stripRight + horizontalMargin
            && cursorY >= topBound
            && cursorY <= stripBottom + bottomMargin;
    }

    /// <summary>
    /// Converts a raw insertion index into the final index after removing the dragged item,
    /// clamping so pinned leading tabs remain untouched.
    /// </summary>
    public static int ComputeReorderTargetIndex(
        int currentIndex,
        int rawInsertIndex,
        int totalItemCount,
        int pinnedPrefixCount = 1)
    {
        if (totalItemCount <= pinnedPrefixCount)
            return pinnedPrefixCount;

        int target = rawInsertIndex > currentIndex ? rawInsertIndex - 1 : rawInsertIndex;
        return Math.Clamp(target, pinnedPrefixCount, totalItemCount - 1);
    }

    /// <summary>
    /// Computes the top-left origin for restoring a maximized window under the cursor while keeping
    /// the cursor at the same relative horizontal position across the window width.
    /// </summary>
    public static (double Left, double Top) ComputeRestoredWindowOrigin(
        double cursorX,
        double cursorY,
        double maximizedLeft,
        double maximizedWidth,
        double normalWidth,
        double titleOffset = 16.0)
    {
        double ratio = maximizedWidth > 0
            ? Math.Clamp((cursorX - maximizedLeft) / maximizedWidth, 0.1, 0.9)
            : 0.5;
        return (cursorX - normalWidth * ratio, cursorY - titleOffset);
    }

    /// <summary>
    /// Computes the local horizontal drop-slot highlight (Left, Width) inside the tab strip
    /// for the insertion position corresponding to <paramref name="cursorX"/>.
    /// </summary>
    public static (double Left, double Width) ComputeDockDropSlot(
        double cursorX,
        double pinnedEnd,
        IReadOnlyList<(double Left, double Right)> sessionTabBounds,
        double stripWidth,
        double preferredSlotWidth = 160.0,
        double minSlotWidth = 48.0)
    {
        if (stripWidth <= 0)
            return (0, 0);

        double minLeft = Math.Clamp(pinnedEnd, 0, stripWidth);
        int insertIndex = ComputeInsertIndex(cursorX, sessionTabBounds, pinnedPrefixCount: 1);
        int sessionInsertOffset = insertIndex - 1;

        double anchorX;
        if (sessionTabBounds.Count == 0)
            anchorX = minLeft;
        else if (sessionInsertOffset <= 0)
            anchorX = sessionTabBounds[0].Left;
        else if (sessionInsertOffset < sessionTabBounds.Count)
            anchorX = sessionTabBounds[sessionInsertOffset].Left;
        else
            anchorX = sessionTabBounds[^1].Right;

        anchorX = Math.Clamp(anchorX, minLeft, stripWidth);

        double maxAvailable = Math.Max(0, stripWidth - minLeft);
        double width = Math.Min(preferredSlotWidth, maxAvailable);
        if (width < minSlotWidth)
            width = Math.Min(minSlotWidth, stripWidth);

        double maxLeft = Math.Max(0, stripWidth - width);
        double left = Math.Clamp(anchorX, Math.Min(minLeft, maxLeft), maxLeft);
        return (left, width);
    }
}
