namespace RemoteDesktops.Services;

public static class RdpDisconnectReasons
{
    public static string? FormatExtendedReason(int code)
    {
        if (code == 0)
            return null;

        string? message = code switch
        {
            1 => "Disconnected by the client.",
            2 => "Logged off by the client.",
            3 => "The remote session timed out due to inactivity.",
            4 => "The remote session exceeded its maximum time limit.",
            5 => "Another connection took over this remote session.",
            6 => "The remote server ran out of memory.",
            7 => "The remote server denied the connection.",
            9 => "The remote server denied the connection because FIPS encryption is required.",
            10 => "Your account does not have permission to sign in remotely.",
            11 => "The remote server requires fresh credentials (saved credentials are not allowed).",
            12 => "The session was disconnected by the user or an administrator.",
            13 => "The user logged off the remote session.",
            256 => "Remote Desktop licensing internal error.",
            257 => "No Remote Desktop License Server is available.",
            258 => "No Remote Desktop client access license is available.",
            259 => "The remote computer received an invalid licensing message.",
            260 => "The client hardware ID does not match the Remote Desktop license.",
            261 => "Client licensing error.",
            262 => "Network error during Remote Desktop licensing.",
            263 => "The licensing protocol ended prematurely.",
            264 => "A licensing message was encrypted incorrectly.",
            265 => "The local Remote Desktop license could not be upgraded or renewed.",
            266 => "The remote computer is not licensed to accept remote connections.",
            267 => "Access denied while creating the local license store.",
            512 => "Invalid credentials or authentication failed.",
            _ => null
        };

        if (message != null)
            return $"{message} (code {code})";

        if (code is >= 768 and <= 4095)
            return $"Remote Desktop protocol error (code {code}).";

        return $"Extended disconnect reason code: {code}.";
    }
}
