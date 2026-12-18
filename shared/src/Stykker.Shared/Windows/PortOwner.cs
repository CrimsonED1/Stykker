using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Stykker.Shared.Windows;

// Welcher Prozess lauscht auf einem TCP-Port? (GetExtendedTcpTable, IPv4 und IPv6). Damit beendet die Zentrale beim
// Ablösen einer App genau den Prozess, der ihren Port hält – nie Prozesse nach ihrem Namen.
[SupportedOSPlatform("windows")]
public static class PortOwner
{
    private const int AfInet = 2, AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;

    // 0 = niemand lauscht (oder die Tabelle war nicht lesbar)
    public static int Of(int port)
    {
        foreach (var family in new[] { AfInet, AfInet6 })
        {
            int pid = Find(family, port);
            if (pid > 0) return pid;
        }
        return 0;
    }

    private static int Find(int family, int port)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpTableOwnerPidListener, 0);
        if (size <= 0) return 0;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidListener, 0) != 0) return 0;
            int count = Marshal.ReadInt32(buffer);
            // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid (je 4 Byte)
            // MIB_TCP6ROW_OWNER_PID: localAddr[16], localScopeId, localPort, remoteAddr[16], remoteScopeId, remotePort, state, pid
            int rowSize = family == AfInet ? 24 : 56;
            int portOffset = family == AfInet ? 8 : 20;
            int pidOffset = family == AfInet ? 20 : 52;
            for (int i = 0; i < count; i++)
            {
                var row = buffer + 4 + i * rowSize;
                int raw = Marshal.ReadInt32(row + portOffset);
                int rowPort = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);   // Netzwerk-Byte-Reihenfolge, untere 16 Bit
                if (rowPort == port) return Marshal.ReadInt32(row + pidOffset);
            }
            return 0;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);
}
