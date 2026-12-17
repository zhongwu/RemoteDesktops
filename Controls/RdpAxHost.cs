using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RemoteDesktops.Controls;

/// <summary>
/// The non-scriptable part of the RDP ActiveX control. Only the first vtable slot is declared,
/// because that is the only member we need. The control can only be given a password through
/// this interface (it is not reachable through IDispatch / <c>dynamic</c>).
/// </summary>
[ComImport]
[Guid("c1e6743a-41c1-4a74-832a-0dd06c1c7a0e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMsTscNonScriptable
{
    void put_ClearTextPassword([MarshalAs(UnmanagedType.BStr)] string value);
}

/// <summary>
/// Hosts the native Windows Remote Desktop ActiveX control without needing generated interop assemblies.
/// </summary>
public sealed class RdpAxHost : AxHost
{
    // Known "NotSafeForScripting" RDP client classes (newest first), used in addition to whatever is
    // registered on this machine. Candidates that don't work are skipped at runtime.
    private static readonly string[] KnownClsids =
    {
        "a0c63c30-f08d-4ab4-907c-34905d770c7d", // MsRdpClient10NotSafeForScripting
        "8b918b82-7985-4c24-89df-c33ad2bbfbcd", // MsRdpClient9NotSafeForScripting
        "a3bc03a0-041d-42e3-ad22-882b7865c9c5", // MsRdpClient8NotSafeForScripting
        "54d38bf7-b1ef-4479-9674-1bd6ea465258", // MsRdpClient7NotSafeForScripting
    };

    private object? _ocx;

    public RdpAxHost(string clsid) : base(clsid)
    {
    }

    public object? Ocx => _ocx;

    protected override void AttachInterfaces()
    {
        _ocx = GetOcx();
    }

    /// <summary>
    /// RDP client classes to try, newest first: everything registered as MsTscAx.MsTscAx.N on this
    /// machine, followed by the well-known CLSIDs.
    /// </summary>
    public static IReadOnlyList<string> GetCandidateClsids()
    {
        var result = new List<string>();

        void Add(string clsid)
        {
            if (Guid.TryParse(clsid, out var guid))
            {
                string normalized = guid.ToString();
                if (!result.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                    result.Add(normalized);
            }
        }

        for (int version = 20; version >= 2; version--)
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey($"MsTscAx.MsTscAx.{version}\\CLSID");
                if (key?.GetValue(null) is string clsid)
                    Add(clsid);
            }
            catch
            {
                // registry access problems just mean fewer candidates
            }
        }

        foreach (string clsid in KnownClsids)
            Add(clsid);

        return result;
    }
}
