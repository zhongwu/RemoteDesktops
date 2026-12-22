using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using RemoteDesktops.Models;

namespace RemoteDesktops.Services;

public sealed record SshTunnelOptions(
    string SshHost,
    int SshPort,
    string SshUsername,
    string SshPrivateKeyPath);

/// <summary>
/// Manages an OpenSSH local port-forwarding tunnel (<c>ssh.exe -L 127.0.0.1:localPort:target:port</c>).
/// Relies on Windows' built-in OpenSSH client, supporting default keys, <c>ssh-agent</c>,
/// <c>~/.ssh/config</c>, and an optional explicit private key path.
/// </summary>
public sealed class SshTunnel : IDisposable
{
    private const int MaxStderrChars = 4096;
    private static readonly TimeSpan DefaultStartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(75);

    private readonly Process _process;
    private bool _disposed;

    public int LocalPort { get; }
    public bool IsRunning => !_disposed && !SafeHasExited(_process);

    private SshTunnel(Process process, int localPort)
    {
        _process = process;
        LocalPort = localPort;
    }

    public static IReadOnlyList<string> BuildArguments(
        SshTunnelOptions options,
        int localPort,
        string targetHost,
        int targetPort)
    {
        ValidateHost(options.SshHost, nameof(options.SshHost));
        ValidatePort(options.SshPort, nameof(options.SshPort));
        ValidatePort(localPort, nameof(localPort));
        ValidateHost(targetHost, nameof(targetHost));
        ValidatePort(targetPort, nameof(targetPort));

        string username = options.SshUsername?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(username))
        {
            if (username.Any(char.IsWhiteSpace) || username.StartsWith('-'))
                throw new ArgumentException("SSH username cannot contain whitespace or start with '-'.", nameof(options));
        }

        string sshHost = options.SshHost.Trim();
        string cleanTarget = targetHost.Trim();
        string formattedTarget = cleanTarget.Contains(':') && !cleanTarget.StartsWith('[')
            ? $"[{cleanTarget}]"
            : cleanTarget;

        var args = new List<string>
        {
            "-N",
            "-T",
            "-o", "ExitOnForwardFailure=yes",
            "-o", "BatchMode=yes",
            "-o", "StrictHostKeyChecking=accept-new",
            "-o", "ConnectTimeout=15",
            "-o", "ServerAliveInterval=30",
            "-o", "ServerAliveCountMax=3",
            "-p", options.SshPort.ToString()
        };

        if (!string.IsNullOrWhiteSpace(options.SshPrivateKeyPath))
        {
            args.Add("-i");
            args.Add(options.SshPrivateKeyPath.Trim());
        }

        args.Add("-L");
        args.Add($"127.0.0.1:{localPort}:{formattedTarget}:{targetPort}");
        args.Add("--");
        args.Add(string.IsNullOrEmpty(username) ? sshHost : $"{username}@{sshHost}");

        return args;
    }

    public static async Task<SshTunnel> StartAsync(
        ConnectionItem connection,
        string targetHost,
        int targetPort,
        CancellationToken ct = default)
    {
        var options = new SshTunnelOptions(
            connection.SshHost,
            connection.SshPort > 0 ? connection.SshPort : 22,
            connection.SshUsername,
            connection.SshPrivateKeyPath);

        int localPort = ReserveEphemeralPort();
        IReadOnlyList<string> args = BuildArguments(options, localPort, targetHost, targetPort);

        var psi = new ProcessStartInfo("ssh.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        var process = new Process { StartInfo = psi };
        var stderr = new StringBuilder();
        object stderrLock = new();

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (stderrLock)
            {
                if (stderr.Length < MaxStderrChars)
                {
                    if (stderr.Length > 0) stderr.AppendLine();
                    stderr.Append(e.Data);
                }
            }
        };

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Failed to start ssh.exe.");
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new InvalidOperationException(
                $"Could not start ssh.exe ({ex.Message}). Make sure the Windows OpenSSH Client feature is installed.",
                ex);
        }

        try { process.StandardInput.Close(); } catch { }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        string GetStderr()
        {
            lock (stderrLock) return stderr.ToString().Trim();
        }

        try
        {
            await WaitForPortReadyAsync(
                localPort,
                () => SafeHasExited(process),
                GetStderr,
                DefaultStartTimeout,
                ct).ConfigureAwait(false);
        }
        catch
        {
            KillProcess(process);
            process.Dispose();
            throw;
        }

        return new SshTunnel(process, localPort);
    }

    internal static async Task WaitForPortReadyAsync(
        int localPort,
        Func<bool> hasExited,
        Func<string> getErrorOutput,
        TimeSpan timeout,
        CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            if (hasExited())
            {
                // Give asynchronous ErrorDataReceived a moment to flush final lines.
                await Task.Delay(50, ct).ConfigureAwait(false);
                string err = getErrorOutput();
                string message = string.IsNullOrWhiteSpace(err)
                    ? "The SSH tunnel exited unexpectedly."
                    : $"SSH tunnel failed: {err}";

                if (err.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
                    message += "\n\nHint: Batch mode is enabled — add your key to ssh-agent or specify a passwordless private key file.";

                throw new InvalidOperationException(message);
            }

            if (IsLocalPortListening(localPort))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timed out waiting for SSH tunnel on 127.0.0.1:{localPort}.");

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
    }

    private static bool IsLocalPortListening(int port)
    {
        foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
        {
            if (ep.Port == port && (ep.Address.Equals(IPAddress.Loopback) || ep.Address.Equals(IPAddress.Any)))
                return true;
        }
        return false;
    }

    private static int ReserveEphemeralPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void ValidateHost(string host, string paramName)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Host cannot be empty.", paramName);

        string trimmed = host.Trim();
        if (trimmed.Any(char.IsWhiteSpace) || trimmed.StartsWith('-') || trimmed.StartsWith('/'))
            throw new ArgumentException("Host cannot contain whitespace or start with '-' or '/'.", paramName);
    }

    private static void ValidatePort(int port, string paramName)
    {
        if (port is <= 0 or > 65535)
            throw new ArgumentException("Port must be between 1 and 65535.", paramName);
    }

    private static bool SafeHasExited(Process process)
    {
        try { return process.HasExited; }
        catch { return true; }
    }

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // process already exited
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        KillProcess(_process);
        try { _process.Dispose(); } catch { }
    }
}
