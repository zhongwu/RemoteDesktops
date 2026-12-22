using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

public class TabDragHelperTests
{
    [Fact]
    public void ShouldTearOff_returns_false_inside_strip_and_within_threshold()
    {
        Assert.False(TabDragHelper.ShouldTearOff(200, 20, 0, 0, 800, 32, threshold: 36));
        Assert.False(TabDragHelper.ShouldTearOff(200, 68, 0, 0, 800, 32, threshold: 36));
        Assert.False(TabDragHelper.ShouldTearOff(-36, 16, 0, 0, 800, 32, threshold: 36));
    }

    [Theory]
    [InlineData(200, -37)]
    [InlineData(200, 69)]
    [InlineData(-37, 16)]
    [InlineData(837, 16)]
    public void ShouldTearOff_returns_true_when_dragged_past_threshold_in_any_direction(double x, double y)
    {
        Assert.True(TabDragHelper.ShouldTearOff(x, y, 0, 0, 800, 32, threshold: 36));
    }

    [Fact]
    public void IsInsideDockZone_matches_strip_plus_margin()
    {
        Assert.True(TabDragHelper.IsInsideDockZone(100, 16, 0, 0, 800, 32, margin: 24));
        Assert.True(TabDragHelper.IsInsideDockZone(-24, 56, 0, 0, 800, 32, margin: 24));
        Assert.False(TabDragHelper.IsInsideDockZone(100, 57, 0, 0, 800, 32, margin: 24));
        Assert.False(TabDragHelper.IsInsideDockZone(825, 16, 0, 0, 800, 32, margin: 24));
    }

    [Fact]
    public void ComputeInsertIndex_never_places_before_pinned_manager_tab()
    {
        var tabs = new (double, double)[] { (120, 240), (240, 360) };

        Assert.Equal(1, TabDragHelper.ComputeInsertIndex(0, tabs, pinnedPrefixCount: 1));
        Assert.Equal(1, TabDragHelper.ComputeInsertIndex(-50, tabs, pinnedPrefixCount: 1));
        Assert.Equal(1, TabDragHelper.ComputeInsertIndex(0, Array.Empty<(double, double)>(), pinnedPrefixCount: 1));
    }

    [Fact]
    public void ComputeInsertIndex_places_before_between_and_after_session_tabs()
    {
        var tabs = new (double, double)[] { (100, 200), (200, 300), (300, 400) };

        Assert.Equal(1, TabDragHelper.ComputeInsertIndex(149, tabs)); // before tab 0 midpoint (150)
        Assert.Equal(2, TabDragHelper.ComputeInsertIndex(151, tabs)); // between tab 0 and tab 1
        Assert.Equal(3, TabDragHelper.ComputeInsertIndex(260, tabs)); // between tab 1 and tab 2
        Assert.Equal(4, TabDragHelper.ComputeInsertIndex(390, tabs)); // after last tab midpoint (350)
    }

    [Theory]
    [InlineData(200, 0, true)]    // top edge of maximized screen
    [InlineData(200, 16, true)]   // title bar
    [InlineData(200, 48, true)]   // tab strip
    [InlineData(200, 100, true)]  // bottom margin (64 + 36)
    [InlineData(200, 101, false)] // past bottom margin
    [InlineData(-25, 48, false)]  // past left margin
    [InlineData(825, 48, false)]  // past right margin
    public void IsInsideWindowDockZone_covers_full_title_bar_when_maximized(double x, double y, bool expected)
    {
        bool actual = TabDragHelper.IsInsideWindowDockZone(
            x, y,
            windowTop: -8,
            stripLeft: 0, stripTop: 32, stripRight: 800, stripBottom: 64,
            horizontalMargin: 24, topMargin: 24, bottomMargin: 36);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(300, 150, true)]  // exact restored window top edge
    [InlineData(300, 149, false)] // above restored window top edge
    [InlineData(76, 190, true)]   // left margin boundary (100 - 24)
    [InlineData(75, 190, false)]  // outside left margin
    [InlineData(924, 190, true)]  // right margin boundary (900 + 24)
    [InlineData(925, 190, false)] // outside right margin
    public void IsInsideWindowDockZone_respects_restored_window_top_and_horizontal_margins(double x, double y, bool expected)
    {
        bool actual = TabDragHelper.IsInsideWindowDockZone(
            x, y,
            windowTop: 150,
            stripLeft: 100, stripTop: 182, stripRight: 900, stripBottom: 214,
            horizontalMargin: 24, topMargin: 24, bottomMargin: 36);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(1, 3, 4, 2)] // moving right: insert before index 3 -> lands at 2 after removal
    [InlineData(3, 1, 4, 1)] // moving left: insert at 1 -> lands at 1
    [InlineData(2, 0, 4, 1)] // never moves before pinned tab
    [InlineData(1, 10, 4, 3)] // clamped to last valid index
    [InlineData(1, 1, 1, 1)] // no session tabs
    public void ComputeReorderTargetIndex_adjusts_and_clamps_properly(int current, int rawInsert, int total, int expected)
    {
        Assert.Equal(expected, TabDragHelper.ComputeReorderTargetIndex(current, rawInsert, total, pinnedPrefixCount: 1));
    }

    [Fact]
    public void ComputeRestoredWindowOrigin_preserves_ratio_and_clamps_edges()
    {
        // Center: ratio = 0.5, normalWidth = 1000 -> left = 960 - 500 = 460
        var center = TabDragHelper.ComputeRestoredWindowOrigin(960, 20, maximizedLeft: 0, maximizedWidth: 1920, normalWidth: 1000, titleOffset: 16);
        Assert.Equal(460, center.Left, 3);
        Assert.Equal(4, center.Top, 3);

        // Far left: ratio clamped to 0.1 -> left = 0 - 100 = -100
        var left = TabDragHelper.ComputeRestoredWindowOrigin(0, 10, maximizedLeft: 0, maximizedWidth: 1920, normalWidth: 1000, titleOffset: 16);
        Assert.Equal(-100, left.Left, 3);
        Assert.Equal(-6, left.Top, 3);

        // Far right: ratio clamped to 0.9 -> left = 1920 - 900 = 1020
        var right = TabDragHelper.ComputeRestoredWindowOrigin(1920, 16, maximizedLeft: 0, maximizedWidth: 1920, normalWidth: 1000, titleOffset: 16);
        Assert.Equal(1020, right.Left, 3);
        Assert.Equal(0, right.Top, 3);
    }

    [Fact]
    public void ComputeDockDropSlot_with_no_session_tabs_highlights_slot_after_pinned_tab()
    {
        var slot = TabDragHelper.ComputeDockDropSlot(
            cursorX: 500,
            pinnedEnd: 96,
            sessionTabBounds: Array.Empty<(double, double)>(),
            stripWidth: 1000,
            preferredSlotWidth: 160);

        Assert.Equal(96, slot.Left, 3);
        Assert.Equal(160, slot.Width, 3);
    }

    [Fact]
    public void ComputeDockDropSlot_tracks_before_between_and_after_existing_tabs()
    {
        var tabs = new (double, double)[] { (96, 236), (236, 376) };

        var beforeFirst = TabDragHelper.ComputeDockDropSlot(100, 96, tabs, stripWidth: 1000, preferredSlotWidth: 160);
        Assert.Equal(96, beforeFirst.Left, 3);
        Assert.Equal(160, beforeFirst.Width, 3);

        var between = TabDragHelper.ComputeDockDropSlot(200, 96, tabs, stripWidth: 1000, preferredSlotWidth: 160);
        Assert.Equal(236, between.Left, 3);
        Assert.Equal(160, between.Width, 3);

        var afterLast = TabDragHelper.ComputeDockDropSlot(600, 96, tabs, stripWidth: 1000, preferredSlotWidth: 160);
        Assert.Equal(376, afterLast.Left, 3);
        Assert.Equal(160, afterLast.Width, 3);
    }

    [Fact]
    public void ComputeDockDropSlot_clamps_within_strip_and_handles_narrow_strips()
    {
        // Almost full strip: anchor at 900 would overflow 1000 with width 160 -> clamped to 840.
        var nearRight = TabDragHelper.ComputeDockDropSlot(
            cursorX: 980,
            pinnedEnd: 96,
            sessionTabBounds: new (double, double)[] { (96, 500), (500, 900) },
            stripWidth: 1000,
            preferredSlotWidth: 160);

        Assert.Equal(840, nearRight.Left, 3);
        Assert.Equal(160, nearRight.Width, 3);

        // Narrow strip smaller than preferredSlotWidth.
        var narrow = TabDragHelper.ComputeDockDropSlot(
            cursorX: 100,
            pinnedEnd: 90,
            sessionTabBounds: Array.Empty<(double, double)>(),
            stripWidth: 120,
            preferredSlotWidth: 160,
            minSlotWidth: 48);

        Assert.Equal(72, narrow.Left, 3);
        Assert.Equal(48, narrow.Width, 3);

        // Zero-width strip returns (0, 0).
        var empty = TabDragHelper.ComputeDockDropSlot(0, 0, Array.Empty<(double, double)>(), stripWidth: 0);
        Assert.Equal((0, 0), empty);
    }
}
