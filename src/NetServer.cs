// Small server for online matches of Mario Strikers Charged Football with the controller mod: the players enter the address of this PC in the game.
// Knows no more than the game needs. The matches run through this server as well, so only this PC has to be reachable.
// The protocol follows the public description in "dwc_network_server_emulator".
// Strikers-Chargedup-Server.exe [-bind <only this address>] [-log <file>] [-data <file>]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

static partial class NetServer
{
    static readonly Encoding L1 = Encoding.GetEncoding(28591);
    const string key = "OWNSRV" /* ours, see srv.s */; static string logFile, dataFile; static IPAddress bind = IPAddress.Any; static bool far /* only for tests: two players on this PC count as two places */; static readonly object lk = new object(); static readonly Random rnd = new Random(); static readonly DateTime t0 = DateTime.Now;
    static void Log(string who, string s)
    {
        if (logFile == null) return; var b = new StringBuilder(); foreach (char c in s) b.Append(c >= ' ' && c < 127 ? c.ToString() : "<" + ((int)c).ToString("x2") + ">");
        lock (logFile) File.AppendAllText(logFile, (DateTime.Now - t0).TotalSeconds.ToString("000.00", System.Globalization.CultureInfo.InvariantCulture) + " " + who + ": " + b + "\r\n");
    }
    static void Say(string s) { Console.WriteLine(DateTime.Now.ToString("HH:mm") + "  " + s); Log("say", s); }
    // address of this PC as the player has typed it into the game, known from the login
    static readonly Dictionary<IPAddress, IPAddress> typed = new Dictionary<IPAddress, IPAddress>();
    static byte[] Me(IPAddress player) { lock (typed) { IPAddress a; if (typed.TryGetValue(player, out a)) return a.GetAddressBytes(); } return (IPAddress.IsLoopback(player) ? IPAddress.Loopback : Lan().DefaultIfEmpty(IPAddress.Loopback).First()).GetAddressBytes(); }
    static List<IPAddress> Lan()
    {
        var r = new List<IPAddress>(); foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(x => x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType != NetworkInterfaceType.Loopback).OrderBy(x => x.GetIPProperties().GatewayAddresses.Count(g => g.Address.AddressFamily == AddressFamily.InterNetwork) > 0 ? 0 : 1))
            foreach (var u in n.GetIPProperties().UnicastAddresses) if (u.Address.AddressFamily == AddressFamily.InterNetwork && u.Address.GetAddressBytes()[0] != 169) r.Add(u.Address); return r;
    }
    // tokens and codes: from the system, nobody can work out the next one from those before
    static byte[] Chance(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
    static string Rand(int n, string a) { var s = new StringBuilder(n); while (s.Length < n) foreach (byte b in Chance(n + 8)) if (b < 256 - 256 % a.Length && s.Length < n) s.Append(a[b % a.Length]); return s.ToString(); }
    class Pace { int n; DateTime t = DateTime.UtcNow; public bool Over(int max) { var now = DateTime.UtcNow; if ((now - t).TotalSeconds > 60) { t = now; n = 0; } return ++n > max; } }   // messages a minute on one connection
    const string AZ = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    static string Md5(string s) { using (var m = MD5.Create()) return string.Concat(m.ComputeHash(L1.GetBytes(s)).Select(x => x.ToString("x2"))); }
    static void Tcp(int port, Action<TcpClient> f)
    {
        var v4 = new TcpListener(bind, port); v4.Start(); foreach (var one in new[] { v4, Tcp6(port) }) { if (one == null) continue; var l = one;
        new Thread(() => { while (true) { TcpClient c; IPAddress a; try { c = l.AcceptTcpClient(); a = From(c).Address; } catch (Exception e) { Log("tcp" + port, e.Message); Thread.Sleep(20); continue; } bool web = port == 80 || port == inner; if (!Enter(a, web, port == inner)) { Log("tcp" + port, "too many from " + a); c.Close(); continue; } try { new Thread(() => { try { c.NoDelay = true; c.SendTimeout = 3000; c.ReceiveTimeout = web ? 10000 : port == 29900 ? 20000 : 60000; Alive(c.Client); f(c); } catch (Exception e) { Log("tcp" + port, "end " + e.GetType().Name + " " + e.Message); } try { c.Close(); } catch { } Leave(a, web, port == inner); }, 524288) { IsBackground = true }.Start(); } catch (Exception e) { Leave(a, web, port == inner); c.Close(); Log("tcp" + port, e.Message); } } }) { IsBackground = true }.Start(); }
    }
    // the connections besides the login: who is not a player has to be quick, a player may keep them for as long as a match lasts
    static bool Wait(TcpClient c, DateTime born) { if ((DateTime.UtcNow - born).TotalSeconds > 60 && !IsOnline(From(c).Address)) return false; for (int i = 0; i < 360; i++) { if (c.Client.Poll(5000000, SelectMode.SelectRead)) return true; if (i >= 11 && !IsOnline(From(c).Address)) return false; } return false; }
    // for a server on the internet, set by compose.yaml: a second port only for the pages, which nobody reaches from outside. In front of it is
    // the program that does the encryption, or a tunnel. Then nobody can log in on port 80 any more. "domain": the name with the encryption
    static int inner; static string domain = ""; static bool hidden;   // hidden: do not write the password to the console, where it would stay in the log
    // ---- http: login (/ac) and everything else
    static readonly Dictionary<string, Dictionary<string, string>> tokens = new Dictionary<string, Dictionary<string, string>>(); 
    // what a game says about itself goes into the data file: only digits and letters, so that nobody can write a line of their own there
    static bool Digits16(string s) { return s.Length > 0 && s.Length < 17 && s.All(c => c >= '0' && c <= '9'); }
    static bool Plain16(string s) { return s.Length < 17 && s.All(c => c >= '0' && c <= '9' || c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z'); }
    static string UnB(string s) { s = Uri.UnescapeDataString(s); if (s.Length == 12 && !s.EndsWith("*") || s == "001000") return s; try { return L1.GetString(Convert.FromBase64String(s.Replace('.', '+').Replace('-', '/').Replace('*', '='))); } catch { return s; } }
    // a login leaves a token for the connections that follow. Of what the game has sent only this stays, and not too many from one address
    static readonly string[] TokenKeys = { "userid", "gsbrcd", "ingamesn", "hw", "lobby", "series", "pid", "challenge", "until", "from", "deny" };
    // the token of a login: only from the address it was made for, and not for somebody who has been banned or thrown out since
    static Dictionary<string, string> TokenOf(string at, IPAddress from)
    {
        Dictionary<string, string> t; lock (tokens) if (!tokens.TryGetValue(at, out t) || long.Parse(t["until"]) < DateTime.UtcNow.Ticks) return null; if (!Home(from) && t["from"] != from.ToString()) return null;
        int lobby = t.ContainsKey("lobby") ? int.Parse(t["lobby"]) : 0, pid = t.ContainsKey("pid") ? int.Parse(t["pid"]) : 0; lock (lk) return !lobbies.ContainsKey(lobby) || Barred(lobby, pid, t["userid"] + (t.ContainsKey("gsbrcd") ? t["gsbrcd"] : ""), t["hw"], from) != null ? null : t;
    }
    static void KeepToken(string t, Dictionary<string, string> p, int max)
    {
        lock (tokens)
        {
            long now = DateTime.UtcNow.Ticks; if (tokens.Count > 1000) foreach (string x in tokens.Where(y => long.Parse(y.Value["until"]) < now).Select(y => y.Key).ToArray()) tokens.Remove(x);
            var mine = tokens.Where(y => y.Value["from"] == p["from"]).OrderBy(y => long.Parse(y.Value["until"])).Select(y => y.Key).ToArray(); if (mine.Length >= max) foreach (string x in mine.Take(mine.Length - max + 1)) tokens.Remove(x);
            if (tokens.Count >= 5000) tokens.Remove(tokens.OrderBy(y => long.Parse(y.Value["until"])).First().Key); tokens[t] = p;
        }
    }
    static string Bb(string s) { return Convert.ToBase64String(L1.GetBytes(s)).Replace('+', '.').Replace('/', '-').Replace('=', '*'); }
    static void Http(TcpClient c)
    {
        var s = c.GetStream(); var hb = new StringBuilder(); var until = DateTime.UtcNow.AddSeconds(15); while (hb.Length < 4 || hb[hb.Length - 1] != '\n' || hb[hb.Length - 2] != '\r' || hb[hb.Length - 3] != '\n') { int b = s.ReadByte(); if (b < 0 || hb.Length > 8000 || DateTime.UtcNow > until) return; hb.Append((char)b); } string h = hb.ToString();
        int len = 0; foreach (string l in h.Split('\n')) if (l.ToLower().StartsWith("content-length:")) len = int.Parse(l.Substring(15).Trim());
        if (len < 0 || len > (h.StartsWith("POST /einstellungen/seite ", StringComparison.Ordinal) ? SheetPost_ : 20000)) return; bool inside = ((IPEndPoint)c.Client.LocalEndPoint).Port == inner && inner > 0; string guest = inside ? Line1(h, "x-forwarded-for") : ""; if (!Hold(guest)) return; try { Http(c, s, h, len, until, inside); } finally { Free(guest); }
    }
    // behind the encryption all visitors come from one address: so many at a time for each of them
    static readonly Dictionary<string, int> held = new Dictionary<string, int>();
    static bool Hold(string who) { if (who == "") return true; lock (held) { int n; held.TryGetValue(who, out n); if (n >= 20) return false; held[who] = n + 1; return true; } }
    static void Free(string who) { if (who != "") lock (held) if (--held[who] <= 0) held.Remove(who); }
    static void Http(TcpClient c, NetworkStream s, string h, int len, DateTime until, bool inside)
    {
        var d = new byte[len]; int g = 0; while (g < len) { int k = s.Read(d, g, len - g); if (k <= 0 || DateTime.UtcNow > until) return; g += k; }
        string body = L1.GetString(d), path = h.Split(' ')[1]; if (inside || IsWeb(h)) { var e = (IPEndPoint)c.Client.RemoteEndPoint; Web(s, h, d, e.AddressFamily == AddressFamily.InterNetwork ? e.Address : From(c).Address, inside); return; } Log("http", h.Replace("\r\n", " | ")); var p = new Dictionary<string, string>();
        foreach (string kv in body.Split('&')) { int i = kv.IndexOf('='); if (i > 0) p[kv.Substring(0, i)] = UnB(kv.Substring(i + 1).Trim()); }
        Log("http", "sent by game: " + string.Join("; ", p.Select(x => x.Key + "=" + x.Value))); string r = "ok";
        if (path.EndsWith("/ac"))
        {
            var o = new Dictionary<string, string> { { "retry", "0" } }; string act = p.ContainsKey("action") ? p["action"].ToLower() : "";
            foreach (string l in h.Split('\n')) if (l.ToLower().StartsWith("host:") || l.ToLower().StartsWith("x-server:")) { IPAddress a; if (IPAddress.TryParse(l.Substring(l.IndexOf(':') + 1).Trim().Split(':')[0], out a) && a.AddressFamily == AddressFamily.InterNetwork) lock (typed) { if (typed.Count > 5000) typed.Clear(); typed[From(c).Address] = a; } }
            if (act == "acctcreate") { o["returncd"] = "002"; o["userid"] = "7" + Rand(12, "0123456789"); }
            else if (act == "login") { var hm = System.Text.RegularExpressions.Regex.Match(path, "/([0-9A-F]{8})/ac$"); p.Remove("pid"); p.Remove("lobby"); p.Remove("deny"); p.Remove("hw"); p.Remove("series"); if (!hm.Success && guard == 2) p["deny"] = "123"; if (hm.Success) UseTicket(hm.Groups[1].Value, p, From(c).Address); p["challenge"] = Rand(8, AZ); string t = "NDS" + Convert.ToBase64String(L1.GetBytes(Rand(60, AZ))); p["until"] = DateTime.UtcNow.AddHours(24).Ticks.ToString(); if (!p.ContainsKey("userid") || !Digits16(p["userid"]) || p.ContainsKey("gsbrcd") && !Plain16(p["gsbrcd"])) { Log("http", "strange player refused"); return; } IPAddress home = From(c).Address; p["hw"] = Hardware(p); p["from"] = home.ToString(); if (!p.ContainsKey("deny") && !SameConsole(p, home)) { p["deny"] = "127"; Say("abgewiesen: dieses Mii gehoert zu einer anderen Konsole"); } if (!p.ContainsKey("deny")) { int own; string bar = Barred(p.ContainsKey("lobby") ? int.Parse(p["lobby"]) : 0, p.ContainsKey("pid") && int.TryParse(p["pid"], out own) ? own : 0, p["userid"] + (p.ContainsKey("gsbrcd") ? p["gsbrcd"] : ""), p["hw"], From(c).Address); if (bar != null) { p["deny"] = bar; Say("abgewiesen: gebannt"); } } foreach (string x in p.Keys.ToArray()) if (!TokenKeys.Contains(x)) p.Remove(x); else if (p[x].Length > 120) p[x] = p[x].Substring(0, 120); KeepToken(t, p, Home(home) ? 400 : 60); if (p.ContainsKey("deny")) { lock (tokens) tokens.Remove(t); o["returncd"] = p["deny"]; } else { o["returncd"] = "001"; o["locator"] = "gamespy.com"; o["challenge"] = p["challenge"]; o["token"] = t; } }
            else { o["returncd"] = "007"; o["statusdata"] = "Y"; o["svchost"] = "n/a"; o["servicetoken"] = "NDS" + Rand(40, AZ); }
            o["datetime"] = DateTime.Now.ToString("yyyyMMddHHmmss"); r = string.Join("&", o.Select(x => x.Key + "=" + Bb(x.Value))) + "\r\n";
        }
        else if (path.EndsWith("/pr")) { string z = new string('0', (p.ContainsKey("words") ? p["words"] : "").Split('\t').Length); r = "prwords=" + Bb(z) + "&returncd=" + Bb("000") + "&datetime=" + Bb(DateTime.Now.ToString("yyyyMMddHHmmss")) + string.Concat("ACEJKP".Select(x => "&prwords" + x + "=" + Bb(z))) + "\r\n"; }
        else if (path.Contains("2.asp"))   // statistics: first a token, then the answer with its check sum
        {
            if (!path.Contains("hash=")) r = Rand(32, AZ);
            else { r = Rank(path, From(c).Address);
                const string k = "DbfBialvJznkQWYuOrRa"; using (var h2 = SHA1.Create()) r += string.Concat(h2.ComputeHash(L1.GetBytes(k + Convert.ToBase64String(L1.GetBytes(r)).Replace('+', '-').Replace('/', '_') + k)).Select(x => x.ToString("x2"))); }
        }
        var q = L1.GetBytes("HTTP/1.0 200 OK\r\nContent-Type: text/plain\r\nNODE: wifiappe1\r\nX-Organization: Nintendo\r\nServer: Nintendo Wii (http)\r\nContent-Length: " + r.Length + "\r\nConnection: close\r\n\r\n" + r); s.Write(q, 0, q.Length); s.Flush();
    }
    // ---- \key\value\...\final\ messages
    static List<KeyValuePair<string, string>> Parse(string m) { var a = m.Split('\\'); var r = new List<KeyValuePair<string, string>>(); for (int i = 1; i + 1 < a.Length; i += 2) r.Add(new KeyValuePair<string, string>(a[i], a[i + 1])); return r; }
    static string Get(List<KeyValuePair<string, string>> l, string k) { foreach (var x in l) if (x.Key == k) return x.Value; return ""; }
    class Player { public int pid, lobby, series = 3; /* as told at the login */ public string name = "Spieler"; public string bound = "", other = ""; /* console this Mii belongs to, and another one that has tried with it */ public string nick = "", user = "", first = "", last = "", status = "0", stat = "", loc = "", key = "", hw = "", addr = ""; public NetworkStream s; public TcpClient old; public int ip; public bool told; public DateTime since, seen; /* seen: last time on the page of the tournament */ public HashSet<int> buddies = new HashSet<int>(), near = new HashSet<int>(); /* near: the others of the lobby, only while both are here */ public Dictionary<int, int[]> sent = new Dictionary<int, int[]>(), given = new Dictionary<int, int[]>(); /* given: own sums the game got at the login; from: sums before the running match: what the game had, what we had */ public Dictionary<int, int[][]> from = new Dictionary<int, int[][]>(); public bool Knows(int p) { return buddies.Contains(p) || near.Contains(p); } }
    static readonly Dictionary<int, Player> online = new Dictionary<int, Player>(); static readonly Dictionary<string, Player> known = new Dictionary<string, Player>(); static int pids = 71000000 + new Random().Next(9000000) * 10; static bool dirty;
    static readonly Dictionary<int, Player> byPid = new Dictionary<int, Player>();   // the same as in known, under its lock
    static Player ByPid(int pid) { Player p; lock (known) return byPid.TryGetValue(pid, out p) ? p : null; }
    static int Int(string s) { int n; return int.TryParse(s, out n) ? n : 0; }
    // when there are too many: those go who have not been here for longest and have nothing in a ranking
    const int MaxKnown = 20000;
    static void Prune()
    {
        HashSet<int> keep; lock (ranks) keep = new HashSet<int>(ranks.Values.Where(e => Num(e, 4) + Num(e, 8) > 0).Select(e => e.pid)); foreach (var x in known.Where(y => y.Value.s == null && !keep.Contains(y.Value.pid)).OrderBy(y => y.Value.since).Take(MaxKnown / 20).ToArray()) { known.Remove(x.Key); byPid.Remove(x.Value.pid); lock (pd) foreach (string k in pd.Keys.Where(z => z.StartsWith(x.Value.pid + "/", StringComparison.Ordinal)).ToArray()) pd.Remove(k); }
    }
    static string B32(long n) { string r = ""; while (n > 0) { r = "0123456789abcdefghijklmnopqrstuv"[(int)(n % 32)] + r; n /= 32; } return r.PadLeft(9, '0'); }
    static Player Who(Dictionary<string, string> t, IPAddress from)
    {
        string g = t.ContainsKey("gsbrcd") ? t["gsbrcd"] : "", id = t["userid"] + g; int has = t.ContainsKey("pid") ? int.Parse(t["pid"]) : 0; lock (known) { Player p; if (has != 0 && !Home(from) && known.Any(x => x.Key != id && x.Value.pid == has)) { Say("abgewiesen: Spielernummer " + has + " gehoert schon jemand anderem"); return null; } if (!known.ContainsKey(id) && !MayJoin(from)) { Say("abgewiesen: zu viele neue Spieler von einem Anschluss"); return null; } if (known.TryGetValue(id, out p) && has != 0 && p.pid != has) { lock (online) { Player on; if (online.TryGetValue(p.pid, out on) && on == p) online.Remove(p.pid); } byPid.Remove(p.pid); p.pid = has; byPid[has] = p; dirty = true; } if (has != 0) foreach (string o in known.Where(x => x.Key != id && x.Value.pid == has).Select(x => x.Key).ToArray()) known.Remove(o); if (p == null) { p = new Player { pid = has != 0 ? has : ++pids, user = t["userid"], nick = B32(long.Parse(t["userid"])) + g }; known[id] = p; byPid[p.pid] = p; dirty = true; } return p; }
    }
    // players, friends and statistics stay when the server is closed
    static void Load()
    {
        if (!File.Exists(dataFile)) return; foreach (string l in File.ReadAllLines(dataFile, L1)) try
        {
            var a = l.Split('\t'); if (a[0] == "P" && a.Length >= 8) { var p = new Player { pid = int.Parse(a[2]), user = a[3], nick = a[4], first = a[5], last = a[6], bound = a.Length > 8 ? a[8] : "" }; foreach (string b in a[7].Split(' ')) if (b != "") p.buddies.Add(int.Parse(b)); if (a.Length > 9) p.since = new DateTime(long.Parse(a[9]), DateTimeKind.Utc); known[a[1]] = p; byPid[p.pid] = p; if (p.pid > pids) pids = p.pid; }
            else if (a[0] == "R" && a.Length == 7 || a[0] == "E" && a.Length == 8) LoadRank(a); else if (a[0] == "L" || a[0] == "S") LoadLobby(a); else if (a[0] == "T") LoadCup(a); else if (a[0] == "B" || a[0] == "N" || a[0] == "G") LoadAdmin(a); else if (a[0] == "M" || a[0] == "W") LoadStaff(a); else if (a[0] == "Y") LoadSheet(a); else if (a[0] == "V") LoadSalt(a); else if (a[0] == "D" && a.Length == 3) pd[a[1]] = L1.GetString(Convert.FromBase64String(a[2])); else LoadHall(a);
        }
        catch (Exception e) { Say("Eine Zeile in " + Path.GetFileName(dataFile) + " ist nicht lesbar und wird ausgelassen: " + e.Message); }
        OldRank();
    }
    static void Keep()
    {
        while (true)
        {
            Thread.Sleep(3000); Seasons(); CupWatch(); if (logFile != null) foreach (var x in AllPipes()) if (x.who != null && x.side == 0) Log("pipe", x.port + ": " + x.n + " and " + x.other.n + " packets"); if (!dirty) continue; dirty = false; var o = new List<string> { "V\t" + Convert.ToBase64String(salt) };
            try { lock (lk) KeepLobbies(o); lock (lk) lock (known) foreach (var x in known) o.Add(string.Join("\t", "P", x.Key, x.Value.pid.ToString(), x.Value.user, x.Value.nick, x.Value.first, x.Value.last, string.Join(" ", x.Value.buddies.ToArray()), x.Value.bound, x.Value.since.Ticks.ToString())); lock (pd) foreach (var x in pd) o.Add("D\t" + x.Key + "\t" + Convert.ToBase64String(L1.GetBytes(x.Value))); KeepRank(o); KeepAdmin(o); KeepStaff(o); KeepSheets(o); KeepHall(o); foreach (string x in o.Where(y => y.IndexOf('\n') >= 0 || y.IndexOf('\r') >= 0).ToArray()) { o.Remove(x); Log("data", "line left out " + x); } File.WriteAllLines(dataFile + ".new", o, L1); if (File.Exists(dataFile)) File.Replace(dataFile + ".new", dataFile, dataFile + ".bak"); else File.Move(dataFile + ".new", dataFile); }
            catch (Exception e) { dirty = true; Log("data", e.Message); }
        }
    }
    static string Short(string s) { s = s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " "); return s.Length > 80 ? s.Substring(0, 80) : s; }
    static void Send(NetworkStream s, string who, string m) { Log(who, "-> " + m); var b = L1.GetBytes(m); lock (s)
        {
#if NET
            if (!s.Socket.Poll(0, SelectMode.SelectWrite)) { s.Socket.Close(); throw new IOException("does not read"); }   // must not hold up the others
#endif
            s.Write(b, 0, b.Length);
        }
    }
    static string Brief(string s) { s = s.Replace('|', ' '); return s.Length > 256 ? s.Substring(0, 256) : s; }
    // messages between two games: numbers with / between them. The program of the game has room for 32 and does not check it
    static bool Proper(string m) { return m.Length <= 400 && m.Split('/').Length <= 33; }
    static void Status(Player from, Player to) { string m = from.s == null ? "|s|0|ss|Offline" : "|s|" + from.status + "|ss|" + from.stat + "|ls|" + from.loc + "|ip|" + from.ip + "|p|0|qm|0"; if (to.s != null) try { Send(to.s, "gpcm " + to.pid, "\\bm\\100\\f\\" + from.pid + "\\msg\\" + m + "\\final\\"); } catch (Exception e) { Log("gpcm " + to.pid, e.Message); } }
    static void Gpcm(TcpClient c)
    {
        var s = c.GetStream(); string ch = Rand(10, AZ), buf = ""; bool bye = false; Player me = null; int count = 0; var minute = DateTime.UtcNow; var born = minute; c.SendTimeout = 1000; Send(s, "gpcm", "\\lc\\1\\challenge\\" + ch + "\\id\\1\\final\\"); var d = new byte[8192];
        try
        {
            while (true)
            {
                int n = s.Read(d, 0, d.Length); if (n <= 0 || buf.Length > 20000 || me == null && (DateTime.UtcNow - born).TotalSeconds > 30) return; buf += L1.GetString(d, 0, n); int e;
                while ((e = buf.IndexOf("\\final\\")) >= 0)
                {
                    string m = buf.Substring(0, e); buf = buf.Substring(e + 7); Log("gpcm " + (me == null ? 0 : me.pid), "<- " + m); if ((DateTime.UtcNow - minute).TotalSeconds > 60) { minute = DateTime.UtcNow; count = 0; } if (++count > 3000) { Say("getrennt: zu viele Nachrichten"); return; } var k = Parse(m); if (k.Count == 0) continue; if (me == null && k[0].Key != "login") return;
                    lock (lk) switch (k[0].Key)
                    {
                        case "login":
                            string at = Get(k, "authtoken"), cc = Get(k, "challenge"); var t = TokenOf(at, From(c).Address); if (me != null || t == null) return; string a = Md5(t["challenge"]);
                            string want = Md5(a + new string(' ', 48) + at + cc + ch + a), proof = Md5(a + new string(' ', 48) + at + ch + cc + a); if (want != Get(k, "response")) { Log("gpcm", "response WRONG"); return; }
                            me = Who(t, From(c).Address); if (me == null) return; if (me.bound == "" && t.ContainsKey("hw") && t["hw"] != "") { me.bound = t["hw"]; dirty = true; } bool cut = me.s != null; if (me.old != null && me.s != null) me.old.Close(); me.key = t["userid"] + (t.ContainsKey("gsbrcd") ? t["gsbrcd"] : ""); me.hw = t.ContainsKey("hw") ? t["hw"] : ""; me.addr = From(c).Address.ToString(); me.old = c; c.ReceiveTimeout = 0; me.s = s; me.told = false; me.near.Clear(); lock (ranks) me.sent.Clear(); me.ip = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(From(c).Address.GetAddressBytes(), 0)); me.name = t.ContainsKey("ingamesn") ? new string(t["ingamesn"].Where(x => x >= 32 && x < 127 || x > 160).Take(20).ToArray()) : "Spieler"; me.lobby = t.ContainsKey("lobby") ? int.Parse(t["lobby"]) : 0; me.series = t.ContainsKey("series") ? int.Parse(t["series"]) : 3; me.since = DateTime.UtcNow; CupLogin(me.lobby, me.pid, cut); string ln = me.lobby != 0 && lobbies.ContainsKey(me.lobby) ? ", Lobby " + lobbies[me.lobby].name : ""; lock (online) online[me.pid] = me; Say("angemeldet: " + me.name + ln + "   (" + online.Count + " da)");
                            Send(s, "gpcm " + me.pid, "\\lc\\2\\sesskey\\" + (200000000 + me.pid) + "\\proof\\" + proof + "\\userid\\" + me.user + "\\profileid\\" + me.pid + "\\uniquenick\\" + me.nick + "\\lt\\" + Rand(22, AZ) + "__\\id\\" + Get(k, "id") + "\\final\\"); break;
                        case "ka": Send(s, "gpcm " + me.pid, "\\ka\\\\final\\"); break;
                        case "logout": bye = true; return;
                        case "getprofile":
                            Player q = ByPid(Int(Get(k, "profileid"))) ?? me;
                            Send(s, "gpcm " + me.pid, "\\pi\\\\profileid\\" + q.pid + "\\nick\\" + q.nick + "\\userid\\" + q.user + "\\email\\" + q.nick + "@nds\\sig\\" + Rand(32, "0123456789abcdef") + "\\uniquenick\\" + q.nick + "\\pid\\11" + (q.first != "" ? "\\firstname\\" + q.first : "") + (q.last != "" ? "\\lastname\\" + q.last : "") + "\\lon\\0.000000\\lat\\0.000000\\loc\\\\id\\" + Get(k, "id") + "\\final\\"); break;
                        case "updatepro": if (Get(k, "firstname") != "") me.first = Short(Get(k, "firstname")); if (Get(k, "lastname") != "") me.last = Short(Get(k, "lastname")); dirty = true; break;
                        case "status": if (!me.told) { me.told = true; foreach (var o in me.buddies.Concat(me.near).Distinct().Select(ByPid).ToArray()) if (o != null && o != me && o.Knows(me.pid)) Status(o, me); } me.status = Brief(k[0].Value); me.stat = Brief(Get(k, "statstring")); me.loc = Brief(Get(k, "locstring")); foreach (var o in All()) if (o != me && o.Knows(me.pid)) Status(me, o); break;
                        case "addbuddy":
                            int np = int.Parse(Get(k, "newprofileid")); if (me.buddies.Count >= 200) break; Player b = ByPid(np); if (b != null && b != me && Mates(me, b)) { me.near.Add(np); Send(s, "gpcm " + me.pid, "\\bm\\4\\f\\" + np + "\\date\\1\\msg\\\\final\\"); Status(b, me); if (b.Knows(me.pid)) Status(me, b); break; } me.buddies.Add(np); dirty = true;
                            if (b != null && b.s != null) { if (b.buddies.Contains(me.pid)) { Send(s, "gpcm " + me.pid, "\\bm\\4\\f\\" + np + "\\date\\1\\msg\\\\final\\"); Status(b, me); Status(me, b); } else Send(b.s, "gpcm " + np, "\\bm\\2\\f\\" + me.pid + "\\date\\1\\msg\\\r\n\r\n|signed|" + Rand(32, "0123456789abcdef") + "\\final\\"); } break;
                        case "authadd": { int fp = int.Parse(Get(k, "fromprofileid")); Player f = ByPid(fp); if (f != null && f.buddies.Contains(me.pid)) { f.buddies.Add(me.pid); dirty = true; if (f.s != null) { Send(f.s, "gpcm " + fp, "\\bm\\4\\f\\" + me.pid + "\\date\\1\\msg\\\\final\\"); Status(me, f); Status(f, me); } } break; }
                        case "delbuddy": me.near.Remove(int.Parse(Get(k, "delprofileid"))); me.buddies.Remove(int.Parse(Get(k, "delprofileid"))); dirty = true; break;
                        case "bm": { Player to; lock (online) online.TryGetValue(Int(Get(k, "t")), out to); if (to != null && to.s != null && (Mates(me, to) || to.Knows(me.pid)) && Proper(Get(k, "msg"))) Send(to.s, "gpcm " + to.pid, "\\bm\\1\\f\\" + me.pid + "\\msg\\" + Get(k, "msg") + "\\final\\"); break; }
                        default: Log("gpcm", "unknown " + k[0].Key); break;
                    }
                }
            }
        }
        finally { lock (lk) if (me != null && me.s == s) { if (!bye) CupQuit(me); me.s = null; lock (online) online.Remove(me.pid); foreach (var o in All()) if (o != me && o.Knows(me.pid)) { try { Status(me, o); } catch { } o.near.Remove(me.pid); } me.near.Clear(); Say("abgemeldet   (" + online.Count + " da)"); } }
    }
    static Player[] All() { lock (online) return online.Values.ToArray(); }
    static void Gpsp(TcpClient c)
    {
        var s = c.GetStream(); string buf = ""; var d = new byte[8192]; var born = DateTime.UtcNow; var pace = new Pace();
        while (Wait(c, born)) { int n = s.Read(d, 0, d.Length); if (n <= 0 || buf.Length > 20000) return; buf += L1.GetString(d, 0, n); int e; while ((e = buf.IndexOf("\\final\\")) >= 0) { string m = buf.Substring(0, e); buf = buf.Substring(e + 7); Log("gpsp", "<- " + m); if (pace.Over(120) || !IsOnline(From(c).Address)) return; var k = Parse(m); string r = "\\otherslist\\"; foreach (string o in Get(k, "opids").Split('|').Take(200)) { Player q = ByPid(Int(o)); r += "\\o\\" + o + "\\uniquenick\\" + (q == null ? "" : q.nick); } Send(s, "gpsp", r + "\\oldone\\\\final\\"); } }
    }
    // ---- gamestats
    static byte[] Xor(string m) { int e = m.IndexOf("\\final\\"); if (e < 0) e = m.Length; var b = L1.GetBytes(m); for (int i = 0; i < e; i++) b[i] ^= (byte)"GameSpy3D"[i % 9]; return b; }
    static readonly Dictionary<string, string> pd = new Dictionary<string, string>();
    static void Stats(TcpClient c)
    {
        var s = c.GetStream(); string buf = ""; var d = new byte[8192]; Player me = null; var born = DateTime.UtcNow; var pace = new Pace(); Action<string> put = m => { Log("stats", "-> " + m); var b = Xor(m); s.Write(b, 0, b.Length); }; put("\\lc\\1\\challenge\\" + Rand(10, AZ) + "\\id\\1\\final\\");
        while (true)
        {
            if (!Wait(c, born)) return; int n = s.Read(d, 0, d.Length); if (n <= 0 || buf.Length > 40000) return; buf += L1.GetString(d, 0, n); int e;
            while ((e = buf.IndexOf("\\final\\")) >= 0)
            {
                string m = L1.GetString(Xor(buf.Substring(0, e))); buf = buf.Substring(e + 7); Log("stats", "<- " + m); if (pace.Over(300)) return; var k = Parse(m); if (k.Count == 0) continue; string lid = Get(k, "lid"); string id = Get(k, "pid") + "/" + Get(k, "ptype") + "/" + Get(k, "dindex");
                switch (k[0].Key)
                {
                    case "auth": put("\\lc\\2\\sesskey\\" + Rand(9, "123456789") + "\\proof\\0\\id\\1\\final\\"); break;
                    case "authp": { var t = TokenOf(Get(k, "authtoken"), From(c).Address); if (t != null) lock (lk) me = Who(t, From(c).Address); put("\\pauthr\\" + (me == null ? "-3" : me.pid.ToString()) + "\\lid\\" + lid + "\\final\\"); break; }
                    case "ka": put("\\ka\\\\final\\"); break;
                    case "setpd": { int i = m.IndexOf("\\data\\"); if (me == null || Get(k, "pid") != me.pid.ToString() || !Plain16(Get(k, "ptype")) || !Plain16(Get(k, "dindex"))) return; lock (pd) if (pd.ContainsKey(id) || pd.Keys.Count(x => x.StartsWith(me.pid + "/", StringComparison.Ordinal)) < 8) pd[id] = i < 0 ? "" : m.Substring(i + 6, Math.Min(4000, m.Length - i - 6)); dirty = true; put("\\setpdr\\1\\lid\\" + lid + "\\pid\\" + Get(k, "pid") + "\\mod\\1\\final\\"); break; }
                    case "getpd": { if (me == null) return; string v; lock (pd) if (!pd.TryGetValue(id, out v)) v = ""; if (v == "" && Get(k, "keys") != "") v = string.Concat(Get(k, "keys").Split('\x01').Where(x => x != "").Select(x => "\\" + x + "\\")); put("\\getpdr\\1\\lid\\" + lid + "\\pid\\" + Get(k, "pid") + "\\mod\\1\\length\\" + v.Length + "\\data\\" + v + "\\final\\"); break; }
                }
            }
        }
    }
    // ---- list of open games: UDP 27900 (announce) and TCP 28910 (search)
    class Host { public IPEndPoint ep; public byte[] id; public string chal; public bool ok; public Dictionary<string, string> v = new Dictionary<string, string>(); public DateTime last; }
    static readonly Dictionary<uint, Host> hosts = new Dictionary<uint, Host>(); static Udp2 qr, nn;
    static Udp2 Udp(int port) { return new Udp2(port); }
    static void Qr()
    {
        while (true)
        {
            var ep = new IPEndPoint(IPAddress.Any, 0); byte[] d; try { d = qr.Receive(ref ep); } catch (SocketException) { continue; } if (d.Length < 5 || d.Length > 1500) continue;
            try
            {
                if (d[0] == 0x53) { var a = d.Length > 3 && d[3] == '3' ? AskCup(d, ep.Address) : d.Length > 3 && d[3] == '2' ? AskMates(d, ep.Address) : AskLobby(d, ep.Address); if (a != null) qr.Send(a, a.Length, ep); continue; } if (d[0] == 9) { Log("qr " + ep.Port, "available? " + L1.GetString(d, 5, d.Length - 5)); var a = new byte[] { 0xfe, 0xfd, 9, 0, 0, 0, 0 }; qr.Send(a, a.Length, ep); continue; }
                uint id = BitConverter.ToUInt32(d, 1); Host h; lock (hosts) { foreach (uint x in hosts.Where(y => (DateTime.Now - y.Value.last).TotalSeconds > 120).Select(y => y.Key).ToArray()) hosts.Remove(x); bool there = hosts.TryGetValue(id, out h); if (there && !h.ep.Address.Equals(ep.Address) && !Home(ep.Address)) continue; if (!there && (!IsOnline(ep.Address) || hosts.Count >= 500 || hosts.Values.Count(y => y.ep.Address.Equals(ep.Address)) >= 8)) continue; if (!there) hosts[id] = h = new Host { id = d.Skip(1).Take(4).ToArray() }; h.ep = ep; h.last = DateTime.Now; }
                if (d[0] == 3)
                {
                    string[] q = L1.GetString(d, 5, d.Length - 5).TrimEnd('\0').Split('\0'); var v = new Dictionary<string, string>(); for (int i = 0; i + 1 < q.Length; i += 2) v[q[i]] = q[i + 1]; Log("qr " + ep.Port, "announce " + string.Join(";", v.Select(x => x.Key + "=" + x.Value)));
                    IPAddress lip; if (v.ContainsKey("localip0") && (!IPAddress.TryParse(v["localip0"], out lip) || lip.AddressFamily != AddressFamily.InterNetwork)) v["localip0"] = "0.0.0.0"; if (v.ContainsKey("localport")) v["localport"] = (Int(v["localport"]) & 65535).ToString();   // others get this to read
                    if (v.ContainsKey("dwc_pid") && !Own(Int(v["dwc_pid"]), ep.Address)) { Log("qr " + ep.Port, "number of somebody else"); continue; } if (v.ContainsKey("statechanged") && v["statechanged"] == "2") { lock (hosts) hosts.Remove(id); continue; }
                    lock (hosts) h.v = v; if (h.chal == null) { h.chal = Rand(6, AZ) + "00" + BitConverter.ToString(ep.Address.GetAddressBytes()).Replace("-", "") + ep.Port.ToString("X4"); var m = new byte[] { 0xfe, 0xfd, 1 }.Concat(h.id).Concat(L1.GetBytes(h.chal + "\0")).ToArray(); qr.Send(m, m.Length, ep); }
                }
                else if (d[0] == 1) { h.ok = true; Log("qr " + ep.Port, "answer to challenge"); var m = new byte[] { 0xfe, 0xfd, 0x0a }.Concat(h.id).ToArray(); qr.Send(m, m.Length, ep); }
            }
            catch (Exception e) { Log("qr", e.ToString()); }
        }
    }
    static bool Own(int pid, IPAddress a) { if (Home(a)) return true; Player p; lock (online) return online.TryGetValue(pid, out p) && p.ip == Num4(a); }   // is this the number of somebody at this address?
    // what one game may send to another through here: the help for a connection, or a command: "SBCM", version, command, length, port, address, number of the player, up to 128 bytes
    static bool Order(byte[] b, IPAddress from) { if (b.Length == 10) return b[0] == 0xfd && b[1] == 0xfc && b[2] == 0x1e && b[3] == 0x66 && b[4] == 0x6a && b[5] == 0xb2; return b.Length >= 20 && b.Length <= 148 && b[0] == 'S' && b[1] == 'B' && b[2] == 'C' && b[3] == 'M' && b[9] == b.Length - 20 && Own(BitConverter.ToInt32(b, 16), from); }
    static string Str(byte[] d, ref int i) { int a = i; while (d[i] != 0) i++; string r = L1.GetString(d, a, i - a); i++; return r; }
    static void Browser(TcpClient c)
    {
        var s = c.GetStream(); var from = From(c); var buf = new List<byte>(); var d = new byte[4096]; bool first = true; EncX enc = null; var born = DateTime.UtcNow; var pace = new Pace();
        while (true)
        {
            if (!Wait(c, born)) return; int n = s.Read(d, 0, d.Length); if (n <= 0) return; buf.AddRange(d.Take(n));
            while (buf.Count >= 2 && buf.Count >= (buf[0] << 8 | buf[1]))
            {
                int len = buf[0] << 8 | buf[1]; if (len < 3 || len > 4000 || pace.Over(600)) return; var p = buf.Take(len).ToArray(); buf.RemoveRange(0, len);
                if (p[2] == 0)
                {
                    int i = 9; string qg = Str(p, ref i), gn = Str(p, ref i); var ch = p.Skip(i).Take(8).ToArray(); i += 8; string f = Str(p, ref i), fl = Str(p, ref i); int opt = p[i] << 24 | p[i + 1] << 16 | p[i + 2] << 8 | p[i + 3]; var fields = fl.Split('\\').Where(x => x.Trim() != "").ToArray(); var o = new List<byte>();
                    if (f == "" && fl == "" || (opt & 2) != 0) { o.AddRange(from.Address.GetAddressBytes()); o.Add(0x19); o.Add(0x64); Log("search", "own address"); }
                    else
                    {
                        if (fields.Length > 40 || !IsOnline(from.Address)) return; o.AddRange(new byte[] { 127, 0, 0, 9 }); /* the "own address" of the asking game, made up: if it were the one of the host too (two consoles behind one router), they would play directly and not through here: no goals, no victory */ o.AddRange(new byte[] { (byte)(from.Port >> 8), (byte)from.Port, (byte)fields.Length, 0 }); foreach (string x in fields) { o.AddRange(L1.GetBytes(x)); o.Add(0); o.Add(0); }
                        Host[] all; lock (hosts) all = hosts.Values.Where(x => (DateTime.Now - x.last).TotalSeconds < 60 && x.v.ContainsKey("gamename")).ToArray(); int hit = 0;
                        foreach (var h in all) if (Fits(h.v, f) && SameLobby(f, h.v, from.Address))
                            {
                                hit++; int lp = int.Parse(h.v.ContainsKey("localport") ? h.v["localport"] : "0"); o.Add(64 | 16 | 2 | 32 | 8 | 4); o.AddRange(IPAddress.IsLoopback(h.ep.Address) && !h.ep.Address.Equals(from.Address) ? Me(from.Address) : h.ep.Address.GetAddressBytes()); o.Add((byte)(h.ep.Port >> 8)); o.Add((byte)h.ep.Port); o.AddRange((h.v.ContainsKey("localip0") ? IPAddress.Parse(h.v["localip0"]) : IPAddress.Loopback).GetAddressBytes()); o.Add((byte)(lp >> 8)); o.Add((byte)lp); o.AddRange(new byte[4]);
                                foreach (string x in fields) { o.Add(0xff); o.AddRange(L1.GetBytes(h.v.ContainsKey(x) ? h.v[x] : "")); o.Add(0); }
                            }
                        o.Add(0); o.AddRange(new byte[] { 255, 255, 255, 255 }); Log("search", hit + " of " + all.Length + " for " + f + " fields " + fl);
                    }
                    enc = new EncX(); var r = enc.Start(L1.GetBytes(key), ch, o.ToArray()); s.Write(r, 0, r.Length); first = false;
                }
                else if (p[2] == 2)
                {
                    int port = p[7] << 8 | p[8]; var body = p.Skip(9).ToArray(); Host h; lock (hosts) { var ip = new IPAddress(p.Skip(3).Take(4).ToArray()); h = hosts.Values.LastOrDefault(x => x.ep.Port == port && x.ep.Address.Equals(ip)) ?? hosts.Values.LastOrDefault(x => x.ep.Port == port && (Home(from.Address) || IPAddress.IsLoopback(x.ep.Address) && ip.Equals(new IPAddress(Me(from.Address)))));   /* a game on the PC of the server was named with the address of the server */ } Log("search", "message to " + port + (h == null ? " (unknown)" : "") + " " + BitConverter.ToString(body)); if (h == null || !IsOnline(from.Address)) continue; if (!Order(body, from.Address)) { Log("search", "not a command of the game, left out"); continue; }
                    var ck = Chance(4); var m = new byte[] { 0xfe, 0xfd, 6 }.Concat(h.id).Concat(ck).Concat(body).ToArray(); qr.Send(m, m.Length, h.ep);
                }
                else Log("search", "command " + p[2] + " first " + first);
            }
        }
    }
    // ---- helps both consoles to find each other
    // The match itself: every pair gets two ports here, one for each side; what comes in at one goes out at the other. A port serves many
    // matches at a time, told apart by the address of the player: so 40 ports are enough for as many players as the line can carry
    class Pipe { public IPAddress who; public IPEndPoint ep; public DateTime last, second; public int inSecond, port, side, pid; public Pipe other; public long n; }
    static readonly Udp2[] ports = new Udp2[40]; static readonly Dictionary<IPAddress, Pipe>[] pipes = new Dictionary<IPAddress, Pipe>[40]; const int P0 = 27910, MaxPairs = 1000;
    static void OpenPipes()
    {
        for (int i = 0; i < ports.Length; i++) { ports[i] = Udp(P0 + i); pipes[i] = new Dictionary<IPAddress, Pipe>(); } for (int i = 0; i < ports.Length; i++) { int k = i; new Thread(() => Run(k), 262144) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start(); }
    }
    static List<Pipe> AllPipes() { lock (pipes) return pipes.Where(x => x != null).SelectMany(x => x.Values).ToList(); }
    static void Run(int k)
    {
        while (true)
        {
            var ep = new IPEndPoint(IPAddress.Any, 0); byte[] d; try { d = ports[k].Receive(ref ep); } catch (SocketException) { continue; } Pipe p; lock (pipes) if (!pipes[k].TryGetValue(ep.Address, out p)) continue; if (p.who == null || d.Length > 1500) continue; var now = DateTime.Now; if ((now - p.second).TotalSeconds >= 1) { p.second = now; p.inSecond = 0; } if (++p.inSecond > 600) continue; p.ep = ep; p.last = now; p.n++; var o = p.other.ep; if (o != null) try { ports[k ^ 1].Send(d, d.Length, o); } catch (SocketException) { }
            try { Report(p, d); } catch (Exception e) { Log("pipe", e.ToString()); }
        }
    }
    static int Pair(IPAddress a, IPAddress b)
    {
        lock (pipes)
        {
            var now = DateTime.Now; foreach (var x in pipes) foreach (var q in x.Where(y => y.Value.who == null || (now - y.Value.last).TotalSeconds > 60 && (now - y.Value.other.last).TotalSeconds > 60).Select(y => y.Key).ToArray()) x.Remove(q); int all = 0; for (int i = 0; i < pipes.Length; i += 2) all += pipes[i].Count;
            if (all < MaxPairs) for (int n = 0; n < pipes.Length; n += 2) { int i = (n + 2 * all) % pipes.Length; if (pipes[i].ContainsKey(a) || pipes[i + 1].ContainsKey(b)) continue; var p = new Pipe { who = a, last = now, port = i }; var q = new Pipe { who = b, last = now, port = i + 1, side = 1, other = p }; p.other = q; pipes[i][a] = p; pipes[i + 1][b] = q; Say("Spiel verbunden"); return i; }
        }
        Say("Alle Plaetze belegt"); return -1;
    }
    class Side { public IPEndPoint ep; public bool done; public DateTime at = DateTime.Now; }
    static void Natneg()
    {
        var ses = new Dictionary<uint, Dictionary<byte, Side>>(); var pair = new Dictionary<uint, int>();
        while (true)
        {
            var ep = new IPEndPoint(IPAddress.Any, 0); byte[] d; try { d = nn.Receive(ref ep); } catch (SocketException) { continue; } if (d.Length < 21 || d[0] != 0xfd || d[1] != 0xfc) continue; Log("natneg " + ep.Port, "cmd " + d[7] + " " + BitConverter.ToString(d)); byte[] o;
            uint id = BitConverter.ToUInt32(d, 8); if (d.Length > 200 || !IsOnline(ep.Address)) continue;
            if (ses.Count > 100) foreach (uint x in ses.Where(y => y.Value.Values.All(z => (DateTime.Now - z.at).TotalSeconds > 120)).Select(y => y.Key).ToArray()) { ses.Remove(x); pair.Remove(x); } if (ses.Count > 2000) continue; if (!ses.ContainsKey(id) && ses.Count > 40) { var own = ses.Where(y => y.Value.Values.Any(z => z.ep.Address.Equals(ep.Address))).ToArray(); if (own.Length >= 40) { uint x = own.OrderBy(y => y.Value.Values.Max(z => z.at)).First().Key; ses.Remove(x); pair.Remove(x); } }   // nobody can take all of them
            if (d[7] == 0)
            {
                o = d.Take(14).Concat(new byte[] { 0xff, 0xff, 0x6d, 0x16, 0xb5, 0x7d, 0xea }).ToArray(); o[7] = 1; nn.Send(o, o.Length, ep); if (!ses.ContainsKey(id)) ses[id] = new Dictionary<byte, Side>(); var t = ses[id];
                if (d[13] > 1) continue; if (d[14] != 0 || !t.ContainsKey(d[13])) t[d[13]] = new Side { ep = ep, done = t.ContainsKey(d[13]) && t[d[13]].done };
                if (t.Count == 2 && !pair.ContainsKey(id) && t.ContainsKey(0) && t.ContainsKey(1)) { int n = Pair(t[0].ep.Address, t[1].ep.Address); if (n >= 0) pair[id] = n; }
                if (pair.ContainsKey(id)) foreach (byte k in new byte[] { 0, 1 }) if (t.ContainsKey(k) && t.ContainsKey((byte)(1 - k)) && !t[k].done) { int x = P0 + pair[id] + k; o = d.Take(12).Concat(Me(t[k].ep.Address)).Concat(new byte[] { (byte)(x >> 8), (byte)x, 0x42, 0 }).ToArray(); o[7] = 5; nn.Send(o, o.Length, t[k].ep); }
            }
            else if (d[7] == 6) { if (ses.ContainsKey(id) && ses[id].ContainsKey(d[13])) ses[id][d[13]].done = true; }
            else if (d[7] == 0x0a) { o = (byte[])d.Clone(); o[7] = 0x0b; ep.Address.GetAddressBytes().CopyTo(o, 15); o[19] = (byte)(ep.Port >> 8); o[20] = (byte)ep.Port; nn.Send(o, o.Length, ep); }
            else if (d[7] == 0x0c) { o = (byte[])d.Clone(); o[7] = 2; nn.Send(o, o.Length, ep); }
            else if (d[7] == 0x0d) { o = d.Take(21).ToArray(); o[7] = 0x0e; o[14] = 0; nn.Send(o, o.Length, ep); }
        }
    }
    // ---- cipher of the search answers (public algorithm "enctypex")
    class EncX
    {
        byte[] x = new byte[261];
        public byte[] Start(byte[] key, byte[] val, byte[] data)
        {
            var h = new byte[20]; uint r = ~(uint)Environment.TickCount; for (int i = 0; i < 20; i++) { r = r * 0x343FD + 0x269EC3; h[i] = (byte)(r ^ key[i % key.Length] ^ val[i % val.Length]); }
            h[0] = 5 ^ 0xec; h[1] = 0; h[2] = 0; h[6] = 13 ^ 0xea; var v = (byte[])val.Clone(); for (int i = 0; i < 13; i++) v[(key[i % key.Length] * i) & 7] ^= (byte)(v[i & 7] ^ h[7 + i]);
            for (int i = 0; i < 256; i++) x[i] = (byte)i; int n1 = 0, n2 = 0; for (int i = 255; i >= 0; i--) { int t = F5(i, v, ref n1, ref n2); byte b = x[i]; x[i] = x[t]; x[t] = b; }
            x[256] = x[1]; x[257] = x[3]; x[258] = x[5]; x[259] = x[7]; x[260] = x[n1 & 255]; return h.Concat(data.Select(Next)).ToArray();
        }
        int F5(int cnt, byte[] id, ref int n1, ref int n2) { if (cnt == 0) return 0; int mask = 1; if (cnt > 1) do mask = (mask << 1) + 1; while (mask < cnt); int i = 0, t; do { n1 = x[n1 & 255] + id[n2]; n2++; if (n2 >= 8) { n2 = 0; n1 += 8; } t = n1 & mask; if (++i > 11) t %= cnt; } while (t > cnt); return t; }
        byte Next(byte d)
        {
            int a = x[256], b = x[257], c = x[a]; x[256] = (byte)(a + 1); x[257] = (byte)(b + c); a = x[260]; b = x[x[257]]; c = x[a]; x[a] = (byte)b; a = x[x[259]]; x[x[257]] = (byte)a; a = x[x[256]]; x[x[259]] = (byte)a; x[x[256]] = (byte)c;
            b = x[258]; a = x[c]; c = x[259]; b = (a + b) & 255; x[258] = (byte)b; a = b; c = x[c]; b = x[x[257]]; a = x[a]; c = (b + c) & 255; b = x[x[260]]; c = (b + c) & 255; b = x[c]; c = x[x[256]]; a = (a + c) & 255; c = x[b]; b = x[a]; c ^= b ^ d; x[260] = (byte)c; x[259] = d; return (byte)c;
        }
    }
    static void Main(string[] a)
    {
        dataFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Strikers-Server.dat");
        for (int i = 0; i + 1 < a.Length; i += 2) if (a[i] == "-bind") bind = IPAddress.Parse(a[i + 1]); else if (a[i] == "-log") { logFile = a[i + 1]; File.WriteAllText(logFile, ""); } else if (a[i] == "-data") dataFile = a[i + 1]; else if (a[i] == "-far") far = a[i + 1] == "1"; else if (a[i] == "-bind6") bind6 = IPAddress.Parse(a[i + 1]); if (bind.Equals(IPAddress.Any) && bind6 == null && Socket.OSSupportsIPv6) bind6 = IPAddress.IPv6Any;
        int.TryParse(Environment.GetEnvironmentVariable("STRIKERS_WEB"), out inner); domain = (Environment.GetEnvironmentVariable("STRIKERS_DOMAIN") ?? "").Trim().ToLowerInvariant(); if (inner <= 0 || !System.Text.RegularExpressions.Regex.IsMatch(domain, @"^[a-z0-9.-]{3,200}$")) domain = ""; hidden = inner > 0;
        AppDomain.CurrentDomain.UnhandledException += (o, e) => Log("server", e.ExceptionObject.ToString());
        try { Console.Title = Brand + " Server"; } catch { }
        Console.WriteLine(Brand + " Server " + Release + ": fuer den Mod von Mario Strikers Charged Football\r\n");
        int port = 0; try { Load(); NewSalt(); LoadPassword(); foreach (var x in new[] { new { p = 80, f = (Action<TcpClient>)Http }, new { p = 29900, f = (Action<TcpClient>)Gpcm }, new { p = 29901, f = (Action<TcpClient>)Gpsp }, new { p = 29920, f = (Action<TcpClient>)Stats }, new { p = 28910, f = (Action<TcpClient>)Browser } }) { port = x.p; Tcp(x.p, x.f); } if (inner > 0) { port = inner; Tcp(port, Http); } port = 27900; qr = Udp(port); port = 27901; nn = Udp(port); port = P0; OpenPipes(); }
        catch (Exception e) { Say(e is SocketException ? "Anschluss " + port + " ist schon belegt. Laeuft der Server bereits, oder benutzt ein anderes Programm (zum Beispiel ein Webserver) diesen Anschluss?" : e.Message); Console.WriteLine("\r\nEingabetaste zum Schliessen"); Console.ReadLine(); Environment.ExitCode = 1; return; }
        foreach (ThreadStart f in new ThreadStart[] { Qr, Natneg, Keep }) { var run = f; new Thread(() => { while (true) try { run(); } catch (Exception e) { Log("server", e.ToString()); Thread.Sleep(50); } }) { IsBackground = true }.Start(); }   // a broken packet must not end the server
        Console.WriteLine("Im Spiel auf der Seite \"Waehle ein Mii\" das Steuerkreuz druecken und diese Adresse eingeben:\r\n"); if (hidden) Console.WriteLine("    " + (domain != "" ? domain : "die IPv4-Adresse oder den Namen dieses VPS")); else foreach (var x in bind.Equals(IPAddress.Any) ? Lan() : new List<IPAddress> { bind }) Console.WriteLine("    " + x);   // in a container the own address says nothing
        var six = Own6(); if (six != null) Console.WriteLine("\r\nUeber IPv6 (nur mit Strikers-Bruecke):  " + six); Console.WriteLine((hidden ? "" : "\r\nUebers Internet die Adresse oder den Namen des Servers. Offen lassen, solange gespielt wird.\r\n") + "\r\nLobbys und Balance: im Browser " + (domain != "" ? "https://" + domain : "http:// und die Adresse oder den Namen des Servers eingeben") + ". Admin-Passwort: " + (!hidden ? password : madeNow ? password + "\r\n(gerade neu erzeugt und nur dieses eine Mal hier. Es steht auch in " + passwordFile + ")" : "siehe " + passwordFile) + "\r\n" + (Weak(password) ? "\r\nDas Admin-Passwort ist schwach. Unter Einstellungen auf der Webseite laesst sich ein neues erzeugen.\r\n" : "")); Log("server", "ready"); Thread.Sleep(Timeout.Infinite);
    }
}
