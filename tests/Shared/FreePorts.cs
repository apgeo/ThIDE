using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Therion.Tests.Shared;

/// <summary>
/// Free ports for the HTTP servers of the tests, each handed out once in a test run. .NET's own HttpListener
/// (not Windows') keeps one socket per port for the whole process: a server that starts on a port while
/// another is closing on it starts without an error and then has its socket closed with the other's.
/// </summary>
internal static class FreePorts
{
    private static readonly ConcurrentDictionary<int, byte> Given = new();

    public static int Next()
    {
        // The probes stay open until a new port is found, so the system cannot offer the same ones again.
        var probes = new List<TcpListener>();
        try
        {
            while (true)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                probes.Add(probe);
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                if (Given.TryAdd(port, 0)) return port;
            }
        }
        finally { foreach (var probe in probes) probe.Stop(); }
    }
}
