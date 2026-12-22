using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

public class RdpDisconnectReasonsTests
{
    [Fact]
    public void Zero_returns_null()
    {
        Assert.Null(RdpDisconnectReasons.FormatExtendedReason(0));
    }

    [Theory]
    [InlineData(3, "timed out")]
    [InlineData(5, "Another connection took over")]
    [InlineData(10, "permission")]
    [InlineData(11, "fresh credentials")]
    [InlineData(258, "client access license")]
    [InlineData(512, "authentication failed")]
    public void Known_codes_return_human_readable_messages(int code, string expectedFragment)
    {
        string? message = RdpDisconnectReasons.FormatExtendedReason(code);

        Assert.NotNull(message);
        Assert.Contains(expectedFragment, message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"(code {code})", message);
    }

    [Fact]
    public void Protocol_error_range_returns_protocol_error_message()
    {
        string? message = RdpDisconnectReasons.FormatExtendedReason(1024);

        Assert.NotNull(message);
        Assert.Contains("protocol error", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1024", message);
    }

    [Fact]
    public void Unknown_code_returns_fallback_containing_code()
    {
        string? message = RdpDisconnectReasons.FormatExtendedReason(9999);

        Assert.NotNull(message);
        Assert.Contains("9999", message);
    }
}
