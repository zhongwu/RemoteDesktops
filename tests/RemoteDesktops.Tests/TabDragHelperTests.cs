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
}
