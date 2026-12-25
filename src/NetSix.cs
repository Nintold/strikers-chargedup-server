// IPv6 for the server. The game knows only addresses of 4 bytes, so a console never comes by IPv6 itself: at home Strikers-Bruecke.exe (Bridge.cs)
// takes its connections and carries them on. In here a player by IPv6 gets an address of 4 bytes from the range 240.0.0.0/4, which exists nowhere,
// made from the first 64 bits of the real one: those stand for one household, as one IPv4 address does. So all limits and bans work for both
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

partial class NetServer
{
    static IPAddress bind6;   // null: without IPv6
    static byte[] salt;       // own to every server and kept in the data file, so that nobody can look for an address that gives the same 4 bytes
    static void NewSalt() { if (salt != null) return; salt = new byte[16]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(salt); dirty = true; }
    static void LoadSalt(string[] a) { var b = Convert.FromBase64String(a[1]); if (b.Length == 16) salt = b; }

    class Ep6 : IPEndPoint { public readonly IPEndPoint real; public Ep6(IPAddress a, IPEndPoint r) : base(a, r.Port) { real = r; } }
    static IPAddress Known(IPAddress a)
    {
        IPAddress r; if (aliases.TryGetValue(a, out r)) return r; r = Alias(a); if (aliases.Count > 20000) aliases.Clear(); aliases[a] = r; return r;
    }
    // Public IPv4 addresses get such an address as well: the games tell each other the ones they see, so nobody finds out where another player lives
    static readonly System.Collections.Concurrent.ConcurrentDictionary<IPAddress, IPAddress> aliases = new System.Collections.Concurrent.ConcurrentDictionary<IPAddress, IPAddress>();
    static bool Private(byte[] b) { return b.Length == 4 && (b[0] == 127 || b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] < 32); }
    static IPAddress Alias(IPAddress a)
    {
        var b = a.GetAddressBytes(); if (b.Length == 4 && (Private(b) || b[0] == 0 || b[0] >= 224)) return a; if (salt == null) NewSalt(); if (b.Length == 4) return Alias(b); if (b.Length != 16) return IPAddress.None;
        if (b.Take(10).All(x => x == 0) && b[10] == 255 && b[11] == 255) return Alias(new IPAddress(b.Skip(12).ToArray())); return Alias(b.Take(8).ToArray());
    }
    static IPAddress Alias(byte[] b)
    {
        using (var m = SHA256.Create()) { var h = m.ComputeHash(salt.Concat(b).ToArray()); return new IPAddress(new byte[] { (byte)(240 | h[0] & 15 & (h[0] == 255 ? 14 : 15)), h[1], h[2], h[3] }); }   // never 255.x
    }
    static IPEndPoint Known(IPEndPoint e) { var a = Known(e.Address); return a.Equals(e.Address) ? e : new Ep6(a, e); }
    static IPEndPoint From(TcpClient c) { return Known((IPEndPoint)c.Client.RemoteEndPoint); }

    static void Only6(Socket s) { s.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, true); }
    static TcpListener Tcp6(int port) { if (bind6 == null) return null; try { var l = new TcpListener(bind6, port); Only6(l.Server); l.Start(); return l; } catch (SocketException e) { No6(port, e); return null; } }
    static void No6(int port, Exception e) { Log("ipv6", port + ": " + e.Message); if (bind6 != null) { bind6 = null; Say("IPv6 geht hier nicht, der Server ist nur ueber IPv4 erreichbar"); } }

    // one port for both kinds
    class Udp2
    {
        readonly UdpClient a, b; bool turn;
        public Udp2(int port)
        {
            a = Quiet(new UdpClient(new IPEndPoint(bind, port))); if (bind6 == null) return;
            var u = new UdpClient(AddressFamily.InterNetworkV6); try { Only6(u.Client); u.Client.Bind(new IPEndPoint(bind6, port)); b = Quiet(u); } catch (SocketException e) { u.Close(); No6(port, e); }
        }
        static UdpClient Quiet(UdpClient u) { u.Client.ReceiveBufferSize = 262144; try { u.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { /* only Windows needs it */ } return u; }
        public byte[] Receive(ref IPEndPoint ep)
        {
            if (b == null) return First(ref ep);
            while (true)
            {
                var l = new List<Socket> { a.Client, b.Client }; Socket.Select(l, null, null, 5000000); if (l.Count == 0) continue;
                turn = !turn; if (l.Count == 2 ? turn : l[0] == a.Client) return First(ref ep);   // neither kind can keep the other waiting
                var e = new IPEndPoint(IPAddress.IPv6Any, 0); var d = b.Receive(ref e); ep = Known(e); return d;
            }
        }
        byte[] First(ref IPEndPoint ep) { var d = a.Receive(ref ep); ep = Known(ep); return d; }
        public void Send(byte[] d, int n, IPEndPoint ep) { var x = ep as Ep6; if (x == null) a.Send(d, n, ep); else if (x.real.AddressFamily == AddressFamily.InterNetwork) a.Send(d, n, x.real); else if (b != null) b.Send(d, n, x.real); }
    }

    // the address under which others can reach this PC by IPv6: of several the one that stays longest
    static IPAddress Own6()
    {
        if (bind6 == null) return null; if (!bind6.Equals(IPAddress.IPv6Any)) return bind6; IPAddress best = null; long most = -1;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(x => x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType != NetworkInterfaceType.Loopback)) foreach (var u in n.GetIPProperties().UnicastAddresses)
                { if (u.Address.AddressFamily != AddressFamily.InterNetworkV6 || (u.Address.GetAddressBytes()[0] & 0xe0) != 0x20) continue; long t = 0; try { t = u.AddressPreferredLifetime; } catch (Exception) { } if (t > most) { most = t; best = u.Address; } }
        }
        catch (Exception e) { Log("ipv6", e.Message); } return best;
    }
}
