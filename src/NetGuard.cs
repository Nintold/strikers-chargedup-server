// What the server needs on the open internet: limits for connections, own evaluation of the search conditions
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

static partial class NetServer
{
    // ---- connections: at most so many at a time, in all and from one address, and so many a minute
    // and the pages get only a part of them, so that nobody can keep the players out by way of the pages
    const int MaxAll = 1200, MaxWeb = 600, MaxInner = 200, MaxMinute = 1500; static int openWeb, openInner;   // inner: pages behind the encryption, on their own so that they cannot take the place of logins
    class Guest { public int open, web, count; public DateTime since; }
    static readonly Dictionary<IPAddress, Guest> guests = new Dictionary<IPAddress, Guest>(); static int openAll;
    static bool Enter(IPAddress a, bool web, bool proxy)   // proxy: all visitors come from its address
    {
        lock (guests)
        {
            var now = DateTime.UtcNow; if (guests.Count > 2000) foreach (var x in guests.Where(g => g.Value.open == 0 && (now - g.Value.since).TotalSeconds > 60).Select(g => g.Key).ToArray()) guests.Remove(x);
            Guest q; if (!guests.TryGetValue(a, out q)) { if (guests.Count > 20000) return false; guests[a] = q = new Guest { since = now }; }
            if ((now - q.since).TotalSeconds > 60) { q.since = now; q.count = 0; }
            if (openAll >= MaxAll || proxy && openInner >= MaxInner || web && !proxy && (openWeb >= MaxWeb || q.web >= (Home(a) ? 160 : 40)) || !proxy && (q.open >= (Home(a) ? 160 : 80) || ++q.count > MaxMinute)) return false; q.open++; openAll++; if (proxy) openInner++; else if (web) { openWeb++; q.web++; } return true;
        }
    }
    static void Leave(IPAddress a, bool web, bool proxy) { lock (guests) { Guest q; if (guests.TryGetValue(a, out q)) { q.open--; if (web && !proxy) q.web--; } openAll--; if (proxy) openInner--; else if (web) openWeb--; } }
    // notices players whose connection is gone, and keeps idle connections open in the routers
#if NET
    static void Alive(Socket s) { try { s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 60); s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10); s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 6); } catch (Exception e) { Log("server", "keepalive " + e.Message); } }
#else   // only for tools\Test-Rank.ps1
    static void Alive(Socket s) { try { var v = new byte[12]; BitConverter.GetBytes(1).CopyTo(v, 0); BitConverter.GetBytes(60000).CopyTo(v, 4); BitConverter.GetBytes(10000).CopyTo(v, 8); s.IOControl(IOControlCode.KeepAliveValues, v, null); } catch (Exception e) { Log("server", "keepalive " + e.Message); } }
#endif

    static bool Home(IPAddress a) { return !far && Private(a.GetAddressBytes()); }
    static bool IsOnline(IPAddress a) { if (IPAddress.IsLoopback(a)) return true; int ip = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(a.GetAddressBytes(), 0)); lock (online) return online.Values.Any(x => x.ip == ip); }
    // new players: a few a day from one address
    static readonly Dictionary<IPAddress, int> fresh = new Dictionary<IPAddress, int>(); static DateTime freshDay;
    static bool MayJoin(IPAddress a)
    {
        if (Home(a)) return true; lock (fresh) { if (freshDay != DateTime.UtcNow.Date) { freshDay = DateTime.UtcNow.Date; fresh.Clear(); } int n; fresh.TryGetValue(a, out n); if (n >= (far ? 200 : 10) || fresh.Count >= 20000) return false; if (known.Count >= MaxKnown) Prune(); if (known.Count >= MaxKnown) return false; fresh[a] = n + 1; return true; }
    }

    // The number of a Mii and its sign can be seen by others in the game. So that nobody can log in with them as somebody else, a Mii belongs to
    // the console it came with first. In the own network this is left out. The staff can allow another console (page "Spieler" or "Cheat-Schutz")
    static bool SameConsole(Dictionary<string, string> p, IPAddress from)
    {
        if (Home(from)) return true; Player k; lock (known) if (!known.TryGetValue(p["userid"] + (p.ContainsKey("gsbrcd") ? p["gsbrcd"] : ""), out k) || k.bound == "" || k.bound == p["hw"]) return true;
        k.other = p["hw"] == "" ? "?" : p["hw"]; Remark(k.pid, NameOfPid(k.pid), Mk("Anmeldung mit diesem Mii von einer anderen Konsole, abgewiesen"), 0); return false;
    }

    // ---- conditions of a search like: dwc_pid != 5 and (GT = 0 and CO = 0)
    static bool Fits(Dictionary<string, string> v, string f)
    {
        if (f.Trim() == "") return true; if (f.Length > 600) return false;
        var t = Regex.Matches(f, @"'[^']*'|[A-Za-z_][A-Za-z_0-9]*|-?[0-9]+|<>|!=|<=|>=|==|[=<>()]|\S").Cast<Match>().Select(m => m.Value).ToArray(); int i = 0;
        try { bool r = Or(v, t, ref i); if (i != t.Length) throw new FormatException(t[i]); return r; } catch (Exception e) { Log("search", "condition not understood: " + f + " " + e.Message); return false; }
    }
    static bool Word(string[] t, int i, string w) { return i < t.Length && t[i].ToLowerInvariant() == w; }
    static bool Or(Dictionary<string, string> v, string[] t, ref int i) { bool r = And(v, t, ref i); while (Word(t, i, "or")) { i++; bool q = And(v, t, ref i); r = r || q; } return r; }
    static bool And(Dictionary<string, string> v, string[] t, ref int i) { bool r = One(v, t, ref i); while (Word(t, i, "and")) { i++; bool q = One(v, t, ref i); r = r && q; } return r; }
    [ThreadStatic] static int nest;   // no more brackets in each other than the room for it allows
    static bool One(Dictionary<string, string> v, string[] t, ref int i) { if (nest > 20) throw new FormatException("too deep"); nest++; try { return One1(v, t, ref i); } finally { nest--; } }
    static bool One1(Dictionary<string, string> v, string[] t, ref int i)
    {
        if (Word(t, i, "not")) { i++; return !One(v, t, ref i); }
        if (t[i] == "(") { i++; bool r = Or(v, t, ref i); if (t[i] != ")") throw new FormatException(t[i]); i++; return r; }
        string a = Value(v, t[i++]), op = t[i++].ToLowerInvariant(), b = Value(v, t[i++]); if (op == "like") return Like(a, b);
        long x, y; int c = long.TryParse(a, out x) && long.TryParse(b, out y) ? x.CompareTo(y) : string.CompareOrdinal(a, b);
        switch (op) { case "=": case "==": return c == 0; case "!=": case "<>": return c != 0; case "<": return c < 0; case ">": return c > 0; case "<=": return c <= 0; case ">=": return c >= 0; } throw new FormatException(op);
    }
    static bool Like(string a, string b)   // % = anything. Piece by piece from the left, that never takes long
    {
        var w = b.Split('%'); const StringComparison ic = StringComparison.OrdinalIgnoreCase; if (w.Length == 1) return a.Equals(b, ic); string last = w[w.Length - 1]; if (!a.StartsWith(w[0], ic)) return false; int at = w[0].Length;
        for (int i = 1; i < w.Length - 1; i++) { int n = a.IndexOf(w[i], at, ic); if (n < 0) return false; at = n + w[i].Length; } return a.Length - at >= last.Length && a.EndsWith(last, ic);
    }
    static string Value(Dictionary<string, string> v, string t) { if (t[0] == '\'') return t.Length > 1 ? t.Substring(1, t.Length - 2) : ""; if (char.IsDigit(t[0]) || t[0] == '-') return t; if (!char.IsLetter(t[0]) && t[0] != '_') throw new FormatException(t); foreach (var x in v) if (x.Key.Equals(t, StringComparison.OrdinalIgnoreCase)) return x.Value; return "0"; }
}
