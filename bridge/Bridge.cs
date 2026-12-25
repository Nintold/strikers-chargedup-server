// Strikers-Bruecke: the Wii speaks only IPv4. This program runs at home, takes the connections of the game and carries them on to a server that is
// reached by IPv6 (or IPv4, if it has no other). In the game the address of this PC is entered. It serves only the own network and only one server
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
[assembly: AssemblyTitle("Strikers-Bruecke")]

static class Bridge
{
    static readonly int[] tcp = { 80, 28910, 29900, 29901, 29920 }, udp = new[] { 27900, 27901 }.Concat(Enumerable.Range(27910, 40)).ToArray(); const int MaxOpen = 200, MaxFlows = 400;
    static IPAddress bind = IPAddress.Any, server; static string name; static bool de = true; static int open; static readonly object lk = new object();
    static void Say(string g, string e) { Console.WriteLine(DateTime.Now.ToString("HH:mm") + "  " + (de ? g : e)); }
    static bool Near(IPAddress a) { var b = a.GetAddressBytes(); return b[0] == 127 || b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] < 32 || b[0] == 169 && b[1] == 254; }

    // the name is looked up again now and then: at home the address of a server changes
    static IPAddress Find()
    {
        IPAddress a; if (IPAddress.TryParse(name.Trim('[', ']'), out a)) return a;
        try { var all = Dns.GetHostAddresses(name); if (server != null && all.Contains(server)) return server; return all.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetworkV6) ?? all.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork); } catch (Exception) { return null; }
    }
    static TcpClient Dial(IPAddress a, int port) { var c = new TcpClient(a.AddressFamily); try { var r = c.BeginConnect(a, port, null, null); if (!r.AsyncWaitHandle.WaitOne(6000)) throw new IOException("timeout"); c.EndConnect(r); c.NoDelay = true; return c; } catch { c.Close(); throw; } }

    static void Pump(Socket a, Socket b) { var d = new byte[16384]; try { while (true) { int n = a.Receive(d); if (n <= 0) break; for (int i = 0; i < n;) i += b.Send(d, i, n - i, SocketFlags.None); } b.Shutdown(SocketShutdown.Send); } catch (Exception) { try { a.Close(); } catch { } try { b.Close(); } catch { } } }
    static void Carry(TcpClient c, int port)
    {
        TcpClient o = null; try
        {
            c.NoDelay = true; o = Dial(server, port); foreach (var s in new[] { c, o }) s.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            var t = new Thread(() => Pump(o.Client, c.Client), 262144) { IsBackground = true }; t.Start(); Pump(c.Client, o.Client); t.Join();
        }
        catch (Exception) { if (o == null) Say("Der Server antwortet nicht auf Anschluss " + port, "The server does not answer on port " + port); }
        finally { c.Close(); if (o != null) o.Close(); Interlocked.Decrement(ref open); }
    }
    static void Tcp(int port)
    {
        var l = new TcpListener(bind, port); l.Start(); new Thread(() =>
        {
            while (true) try
                {
                    var c = l.AcceptTcpClient(); if (!Near(((IPEndPoint)c.Client.RemoteEndPoint).Address) || Interlocked.Increment(ref open) > MaxOpen) { if (Near(((IPEndPoint)c.Client.RemoteEndPoint).Address)) Interlocked.Decrement(ref open); c.Close(); continue; }
                    try { new Thread(() => Carry(c, port), 262144) { IsBackground = true }.Start(); } catch (Exception) { c.Close(); Interlocked.Decrement(ref open); }
                }
                catch (Exception) { Thread.Sleep(20); }
        }) { IsBackground = true }.Start();
    }

    // every sender gets a port of its own towards the server, so the answers find back
    class Flow { public UdpClient u; public IPEndPoint to; public DateTime last; }
    static int flows;
    static UdpClient Quiet(UdpClient u) { u.Client.ReceiveBufferSize = 262144; try { u.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { } return u; }
    static void Udp(int port)
    {
        var l = Quiet(new UdpClient(new IPEndPoint(bind, port))); var all = new Dictionary<IPEndPoint, Flow>(); new Thread(() =>
        {
            while (true) try
                {
                    var ep = new IPEndPoint(IPAddress.Any, 0); var d = l.Receive(ref ep); if (!Near(ep.Address)) continue; Flow f; var to = server;
                    lock (all) all.TryGetValue(ep, out f); if (f != null && !f.to.Address.Equals(to)) { f.u.Close(); lock (all) all.Remove(ep); f = null; }
                    if (f == null)
                    {
                        if (Interlocked.Increment(ref flows) > MaxFlows) { Interlocked.Decrement(ref flows); continue; }
                        f = new Flow { u = Quiet(new UdpClient(new IPEndPoint(to.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0))), to = new IPEndPoint(to, port), last = DateTime.UtcNow }; lock (all) all[ep] = f; var g = f; var back = ep;
                        new Thread(() => { try { Back(l, g, back); } finally { g.u.Close(); lock (all) { Flow x; if (all.TryGetValue(back, out x) && x == g) all.Remove(back); } Interlocked.Decrement(ref flows); } }, 262144) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
                    }
                    f.last = DateTime.UtcNow; f.u.Send(d, d.Length, f.to);
                }
                catch (Exception) { }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }
    static void Back(UdpClient l, Flow f, IPEndPoint to)
    {
        while (true)
        {
            if (!f.u.Client.Poll(20000000, SelectMode.SelectRead)) { if ((DateTime.UtcNow - f.last).TotalSeconds > 180) return; continue; }
            var ep = new IPEndPoint(f.to.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0); byte[] d; try { d = f.u.Receive(ref ep); } catch (SocketException) { continue; } catch (ObjectDisposedException) { return; }
            if (ep.Address.Equals(f.to.Address) && ep.Port == f.to.Port) { f.last = DateTime.UtcNow; try { l.Send(d, d.Length, to); } catch (SocketException) { } }
        }
    }

    static bool Greet()
    {
        if (server == null) { Say("\"" + name + "\" wurde nicht gefunden", "\"" + name + "\" was not found"); return false; }
        string way = server.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4"; try { Dial(server, 80).Close(); Say("Server erreicht, ueber " + way, "Server reached, by " + way); return true; } catch (Exception) { Say("Der Server antwortet nicht (" + way + "). Es wird weiter versucht", "The server does not answer (" + way + "). Still trying"); return false; }
    }
    static int Main(string[] a)
    {
        de = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de"; string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Strikers-Bruecke.txt"); try { Console.Title = "Strikers-Bruecke"; } catch { }
        for (int i = 0; i < a.Length; i++) if (a[i] == "-bind" && i + 1 < a.Length) bind = IPAddress.Parse(a[++i]); else name = a[i];
        Console.WriteLine(de ? "Strikers-Bruecke: bringt Wii und Dolphin zu einem Strikers Chargedup Server mit IPv6\r\n" : "Strikers-Bruecke: takes Wii and Dolphin to a Strikers Chargedup Server with IPv6\r\n");
        bool ask = name == null; try { if (ask && File.Exists(file)) name = File.ReadAllLines(file).Select(x => x.Trim()).FirstOrDefault(x => x != ""); } catch (Exception) { }
        if (name == null) { Console.Write(de ? "Name oder Adresse des Servers: " : "Name or address of the server: "); name = (Console.ReadLine() ?? "").Trim(); if (name == "") return 1; try { File.WriteAllText(file, name + "\r\n"); } catch (Exception) { } }
        else if (ask) Console.WriteLine((de ? "Server: " + name + "   (steht in Strikers-Bruecke.txt)" : "Server: " + name + "   (kept in Strikers-Bruecke.txt)") + "\r\n");
        server = Find(); bool good = Greet(); int port = 0;
        try { foreach (int p in tcp) { port = p; Tcp(p); } foreach (int p in udp) { port = p; Udp(p); } }
        catch (SocketException) { Say("Anschluss " + port + " ist schon belegt. Laeuft hier auch der Strikers Chargedup Server oder ein Webserver?", "Port " + port + " is in use. Is the Strikers Chargedup Server or a web server running here?"); Console.WriteLine(de ? "\r\nEingabetaste zum Schliessen" : "\r\nPress Enter to close"); Console.ReadLine(); return 1; }
        Console.WriteLine(de ? "\r\nIm Spiel auf der Seite \"Waehle ein Mii\" das Steuerkreuz druecken und diese Adresse eingeben:\r\n" : "\r\nIn the game press the control pad on the page \"Select a Mii\" and enter this address:\r\n");
        foreach (var x in bind.Equals(IPAddress.Any) ? Lan() : new List<IPAddress> { bind }) Console.WriteLine("    " + x); Console.WriteLine(de ? "\r\nOffen lassen, solange gespielt wird.\r\n" : "\r\nLeave this open while you play.\r\n");
        while (true) { Thread.Sleep(good ? 120000 : 10000); var n = Find(); if (n != null && !n.Equals(server)) server = n; if (!good && server != null) try { Dial(server, 80).Close(); good = Greet(); } catch (Exception) { } }
    }
    static List<IPAddress> Lan()
    {
        var r = new List<IPAddress>(); foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(x => x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType != NetworkInterfaceType.Loopback).OrderBy(x => x.GetIPProperties().GatewayAddresses.Count(g => g.Address.AddressFamily == AddressFamily.InterNetwork) > 0 ? 0 : 1))
            foreach (var u in n.GetIPProperties().UnicastAddresses) if (u.Address.AddressFamily == AddressFamily.InterNetwork && u.Address.GetAddressBytes()[0] != 169) r.Add(u.Address); return r;
    }
}
