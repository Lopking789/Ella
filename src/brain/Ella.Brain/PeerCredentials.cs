using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ella.Brain;

[SupportedOSPlatform("linux")]
internal static class PeerCredentials
{
    private const int SolSocket = 1;
    private const int SoPeerCred = 17;

    public static void RequireCurrentUser(Socket socket)
    {
        var length = (uint)Marshal.SizeOf<UnixCredentials>();
        if (GetSocketOption(
                socket.Handle, SolSocket, SoPeerCred, out var credentials, ref length) != 0 ||
            credentials.UserId != GetUserId())
        {
            throw new UnauthorizedAccessException(
                "The Ella IPC peer is not the current Unix user.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnixCredentials
    {
        public int ProcessId;
        public uint UserId;
        public uint GroupId;
    }

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int GetSocketOption(
        IntPtr socket,
        int level,
        int optionName,
        out UnixCredentials optionValue,
        ref uint optionLength);

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUserId();
}
