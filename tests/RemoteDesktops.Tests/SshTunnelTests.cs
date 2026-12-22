using System.Net;
using System.Net.Sockets;
using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

public class SshTunnelTests
{
    [Fact]
    public void BuildArguments_produces_expected_flags_for_basic_tunnel()
    {
        var options = new SshTunnelOptions("bastion.example.com", 2222, "admin", "");

        IReadOnlyList<string> args = SshTunnel.BuildArguments(options, 54321, "10.0.0.5", 3389);

        Assert.Contains("-N", args);
        Assert.Contains("-T", args);
        Assert.Contains("ExitOnForwardFailure=yes", args);
        Assert.Contains("BatchMode=yes", args);
        Assert.Contains("StrictHostKeyChecking=accept-new", args);
        Assert.Equal("2222", ArgAfter(args, "-p"));
        Assert.Equal("127.0.0.1:54321:10.0.0.5:3389", ArgAfter(args, "-L"));
        Assert.DoesNotContain("-i", args);
        Assert.Equal("--", args[^2]);
        Assert.Equal("admin@bastion.example.com", args[^1]);
    }

    [Fact]
    public void BuildArguments_includes_identity_file_and_omits_username_when_blank()
    {
        var options = new SshTunnelOptions("jump.internal", 22, "  ", @" C:\Users\me\.ssh\id_ed25519 ");

        IReadOnlyList<string> args = SshTunnel.BuildArguments(options, 50000, "vnc.internal", 5900);

        Assert.Equal(@"C:\Users\me\.ssh\id_ed25519", ArgAfter(args, "-i"));
        Assert.Equal("jump.internal", args[^1]);
    }

    [Fact]
    public void BuildArguments_wraps_ipv6_target_host_in_brackets()
    {
        var options = new SshTunnelOptions("bastion", 22, "", "");

        IReadOnlyList<string> args = SshTunnel.BuildArguments(options, 50001, "::1", 5900);

        Assert.Equal("127.0.0.1:50001:[::1]:5900", ArgAfter(args, "-L"));
    }

    [Theory]
    [InlineData("-oProxyCommand=bad", "user", "target")]
    [InlineData("host with space", "user", "target")]
    [InlineData("bastion", "-baduser", "target")]
    [InlineData("bastion", "user name", "target")]
    [InlineData("bastion", "user", "-badtarget")]
    [InlineData("bastion", "user", "target host")]
    public void BuildArguments_rejects_option_injection_and_whitespace(string sshHost, string sshUser, string targetHost)
    {
        var options = new SshTunnelOptions(sshHost, 22, sshUser, "");

        Assert.Throws<ArgumentException>(() => SshTunnel.BuildArguments(options, 50002, targetHost, 3389));
    }

    [Fact]
    public async Task WaitForPortReadyAsync_succeeds_when_port_is_listening()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await SshTunnel.WaitForPortReadyAsync(
            port,
            hasExited: () => false,
            getErrorOutput: () => string.Empty,
            timeout: TimeSpan.FromSeconds(3),
            CancellationToken.None);
    }

    [Fact]
    public async Task WaitForPortReadyAsync_throws_with_stderr_when_process_exits_early()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SshTunnel.WaitForPortReadyAsync(
                localPort: 59999,
                hasExited: () => true,
                getErrorOutput: () => "Permission denied (publickey).",
                timeout: TimeSpan.FromSeconds(3),
                CancellationToken.None));

        Assert.Contains("Permission denied", ex.Message);
        Assert.Contains("ssh-agent", ex.Message);
    }

    private static string ArgAfter(IReadOnlyList<string> args, string flag)
    {
        int idx = -1;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == flag) { idx = i; break; }
        }
        Assert.True(idx >= 0 && idx + 1 < args.Count, $"Flag '{flag}' not found with value.");
        return args[idx + 1];
    }
}
