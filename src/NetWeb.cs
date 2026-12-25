// Lobbies: groups of players who only meet each other, with their own balance values and ranking. And the pages in the browser to set them up
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

static partial class NetServer
{
    class Lobby { public int id, max; public string name = "", code = ""; public bool open = true, tree = true; /* everybody sees the code; and who plays, ranking or bracket */ public bool part; /* tournament: starts with fewer players as well */ public int lost, wait, first; /* tournament: 0 again, 1 who left is out, 2 who leads goes on; minutes to wait for somebody, 0 = for ever. Captain first: 0 fewer points as in the original, 1 more points, 2 by chance */ public int[] lev = (int[])Normal.Clone(); public int series = 3, days; public DateTime next; public string last = ""; public Cup cup; /* tournament instead of a ranking */ }   // days and next: reset of the ranking, 0 = never
    static readonly int[] Normal = { 4, 2, 2, 2, 2, 2, 2, 2 };
    static readonly SortedDictionary<int, Lobby> lobbies = new SortedDictionary<int, Lobby> { { 0, new Lobby { name = "Offener Bereich" } } };   // all access under lk; 0 = without a code
    const int MaxLobbies = 500, MaxStats = 5000;

    // ---- the game asks before each login (UDP 27900): "SLB1", player, lobby code, clock. The answer names a ticket for the login
    class Ticket { public int pid, lobby, series = 3; public string deny; public DateTime at; public IPAddress ip; public uint clock; public string ask; public byte[] answer; }
    static readonly Queue<uint> inTurn = new Queue<uint>(); static readonly Dictionary<string, uint> asks = new Dictionary<string, uint>(); static readonly Dictionary<IPAddress, int> perHome = new Dictionary<IPAddress, int>(); static readonly Dictionary<IPAddress, Guest> askedLobby = new Dictionary<IPAddress, Guest>();
    static void Drop(uint id) { Ticket t; if (!tickets.TryGetValue(id, out t)) return; tickets.Remove(id); asks.Remove(t.ask); if (--perHome[t.ip] <= 0) perHome.Remove(t.ip); }   // under tickets
    static readonly Dictionary<uint, Ticket> tickets = new Dictionary<uint, Ticket>();
    static readonly Dictionary<IPAddress, Guest> wrong = new Dictionary<IPAddress, Guest>();
    static int Be(byte[] d, int i) { return d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]; }
    static byte[] Be(int v) { return new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
    static bool Often(Dictionary<IPAddress, Guest> d, IPAddress a, int max, int add)   // more than max a minute from this address?
    {
        lock (d) { var now = DateTime.UtcNow; if (d.Count > 2000) foreach (var x in d.Where(g => (now - g.Value.since).TotalSeconds > 60).Select(g => g.Key).ToArray()) d.Remove(x); Guest q; if (!d.TryGetValue(a, out q)) { if (d.Count > 20000) return true; d[a] = q = new Guest { since = now }; } if ((now - q.since).TotalSeconds > 60) { q.since = now; q.count = 0; } q.count += add; return q.count > max; }
    }
    static byte[] AskLobby(byte[] d, IPAddress from)
    {
        if (d.Length < 16 || d[1] != 'L' || d[2] != 'B' || d[3] != '1') return null; int pid = Be(d, 4) & int.MaxValue; uint clock = (uint)Be(d, 12); string code = L1.GetString(d, 8, 4).TrimEnd('\0');
        if (Often(askedLobby, from, Home(from) ? 6000 : 1000, 1)) return null; lock (tickets)
        {
            var now = DateTime.UtcNow; Ticket old; while (inTurn.Count > 0 && (!tickets.TryGetValue(inTurn.Peek(), out old) || tickets.Count >= 20000 || (now - old.at).TotalMinutes > 5)) Drop(inTurn.Dequeue());   // the oldest makes room: used-up tickets must not keep others out
            string ask = from + "/" + pid + "/" + clock; uint had; if (asks.TryGetValue(ask, out had)) return tickets[had].answer;   // asked again because the answer was lost
            int mine; perHome.TryGetValue(from, out mine); if (mine >= 300) Drop(tickets.Where(x => x.Value.ip.Equals(from)).OrderBy(x => x.Value.at).First().Key);
            var t = new Ticket { pid = pid, at = now, ip = from, clock = clock, ask = ask }; int[] lev = Normal; int series = 3, left = -1, cup = 0, first = 0;
            lock (lk)
            {
                Lobby l = code == "" ? lobbies[0] : Often(wrong, from, 10, 0) ? null : lobbies.Values.FirstOrDefault(x => x.id != 0 && x.code == code);
                if (l == null) { Often(wrong, from, 10, 1); t.deny = "121"; Say("abgewiesen: Lobby-Code unbekannt"); }
                else if (guard == 2 && (d.Length < 24 || d[16] < ModV)) { t.deny = "123"; Say("abgewiesen: Mod-Version zu alt, gebraucht wird " + ModName); }
                else if (l.cup != null && (d.Length < 20 || d[16] < 29)) { t.deny = "123"; Say("abgewiesen: Turnier braucht den Mod ab v29"); }
                else if ((t.deny = Barred(l.id, pid, "", "", from)) != null) Say("abgewiesen: gebannt");
                else if (!Clean(d, pid, NameOfPid(pid))) { t.deny = "126"; Say("abgewiesen: veraendertes Spiel oder Cheat-Codes"); }
                else if (l.cup != null ? !CupMayJoin(l, pid) : l.max > 0 && Count(l.id, pid) >= l.max) { t.deny = "122"; Say("abgewiesen: Lobby \"" + l.name + "\" ist voll"); }
                else { t.lobby = l.id; lev = l.lev; first = l.first; series = t.series = l.series; cup = l.cup == null ? 0 : 1; if (l.days > 0) left = (int)Math.Max(0, Math.Min(5000000, (l.next - DateTime.Now).TotalMinutes)); }
                uint id; do id = 0x80000000u | BitConverter.ToUInt32(Chance(4), 0); while (tickets.ContainsKey(id)); int v = 0; foreach (int x in lev) v = v << 4 | x;
                t.answer = new byte[] { 0xfe, 0xfd, (byte)'L', (byte)'1' }.Concat(Be((int)clock)).Concat(Be((int)id)).Concat(Be(v)).Concat(new byte[] { (byte)series, (byte)cup, (byte)first, 0 }).Concat(Be(left)).ToArray(); tickets[id] = t; asks[ask] = id; inTurn.Enqueue(id); perHome.TryGetValue(from, out mine); perHome[from] = mine + 1;   // from v27 on: matches of a series, (v29) tournament, (v30) who chooses the captain first, 0, minutes until the ranking starts again
            }
            Log("lobby", "player " + pid + " code " + code + " -> " + t.lobby + " " + t.deny); return t.answer;
        }
    }
    // who else is in the lobby, for the list of friends: "SLB2", ticket or player, 0, clock -> FE FD "L2", clock, how many, each number and name (10 letters)
    const int MaxFriends = 40; static readonly Dictionary<IPAddress, Guest> asked = new Dictionary<IPAddress, Guest>();
    static byte[] AskMates(byte[] d, IPAddress from)
    {
        if (d.Length < 16 || Often(asked, from, 4000, 1)) return null; uint who = (uint)Be(d, 4); int pid = 0, lobby = -1;
        if (who >= 0x80000000u) lock (tickets) { Ticket t; if (!tickets.TryGetValue(who, out t) || !t.ip.Equals(from) || t.deny != null) return null; pid = t.pid; lobby = t.lobby; }
        else { Player p; lock (online) if (!online.TryGetValue((int)who, out p) || p.ip != IPAddress.NetworkToHostOrder(BitConverter.ToInt32(from.GetAddressBytes(), 0))) return null; if (!Clean(d, p.pid, p.name)) { Throw(p); return null; } pid = p.pid; lobby = p.lobby; }
        Player[] l; lock (online) l = online.Values.Where(x => x.lobby == lobby && x.pid != pid).OrderBy(x => x.pid).Take(MaxFriends).ToArray(); var o = new List<byte> { 0xfe, 0xfd, (byte)'L', (byte)'2' }; o.AddRange(d.Skip(12).Take(4)); o.AddRange(Be(l.Length));
        foreach (var x in l) { o.AddRange(Be(x.pid)); o.AddRange(Encoding.BigEndianUnicode.GetBytes((x.name.Length > 10 ? x.name.Substring(0, 10) : x.name).PadRight(10, '\0'))); } return o.ToArray();
    }
    static bool Mates(Player a, Player b) { return a.s != null && b.s != null && a.lobby == b.lobby && a.lobby >= 0; }
    static int Count(int lobby, int but) { lock (online) return online.Values.Count(x => x.lobby == lobby && x.pid != but); }
    // login with a ticket or, from older versions of the mod, with the number of the player itself
    static bool UseTicket(string hex, Dictionary<string, string> p, IPAddress from)
    {
        uint v = Convert.ToUInt32(hex, 16); if (v < 0x80000000u) { p["pid"] = v.ToString(); if (guard == 2) p["deny"] = "123"; return guard < 2; }
        lock (tickets) { Ticket t; if (!tickets.TryGetValue(v, out t) || !t.ip.Equals(from)) { p["deny"] = "120"; return false; } p["pid"] = t.pid.ToString(); p["lobby"] = t.lobby.ToString(); p["series"] = t.series.ToString(); if (t.deny != null) p["deny"] = t.deny; return t.deny == null; }
    }
    // random opponents only from the own lobby
    static bool SameLobby(string filter, Dictionary<string, string> host, IPAddress from)
    {
        var m = System.Text.RegularExpressions.Regex.Match(filter, @"dwc_pid\s*!=\s*'?(\d{1,10})"); if (!m.Success || !host.ContainsKey("dwc_pid")) return true; if (!Own(Int(m.Groups[1].Value), from)) return false;
        int l = LobbyOf(m.Groups[1].Value), a, b; return l == LobbyOf(host["dwc_pid"]) && int.TryParse(m.Groups[1].Value, out a) && int.TryParse(host["dwc_pid"], out b) && CupPair(l, a, b);
    }
    static int LobbyOf(string pid) { int n; Player p; if (!int.TryParse(pid, out n)) return 0; lock (online) return online.TryGetValue(n, out p) ? p.lobby : 0; }
    static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }
    static string UnB64(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }
    static void KeepLobbies(List<string> o)
    {
        foreach (var l in lobbies.Values) o.Add(string.Join("\t", "L", l.id.ToString(), B64(l.name), l.code, l.open ? "0" : "1", l.max.ToString(), string.Concat(l.lev), l.series.ToString(), l.days.ToString(), l.next.Ticks.ToString(), B64(l.last), l.cup == null ? "0" : "1", l.tree ? "1" : "0", l.lost.ToString(), l.wait.ToString(), l.first.ToString(), l.part ? "1" : "0")); foreach (var l in lobbies.Values) KeepCup(o, l);
    }
    static void LoadLobby(string[] a)
    {
        if (a[0] == "S") { oldStats.Add(a); return; } int id = int.Parse(a[1]); var l = lobbies[id] = new Lobby { id = id, name = UnB64(a[2]), code = a[3], open = a[4] != "1", tree = a[4] != "1", max = int.Parse(a[5]), lev = a[6].Select(c => c - '0').ToArray() };
        if (a.Length > 10) { l.series = int.Parse(a[7]); l.days = int.Parse(a[8]); l.next = new DateTime(long.Parse(a[9])); l.last = UnB64(a[10]); } if (a.Length > 15) { l.tree = a[12] == "1"; l.lost = int.Parse(a[13]); l.wait = int.Parse(a[14]); l.first = int.Parse(a[15]); } if (a.Length > 16) l.part = a[16] == "1"; if (a.Length > 11 && a[11] == "1" && Sizes.Contains(l.max)) l.cup = new Cup(l.max);
    }

    // ---- pages. Everybody sees the lobbies, admin and moderators (NetStaff.cs) can change them. All texts go through T (NetText.cs)
    static readonly object signing = new object();
    static string Secret() { var b = new byte[24]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return BitConverter.ToString(b).Replace("-", ""); }
    static bool Equal(string a, string b) { using (var h = SHA256.Create()) { byte[] x = h.ComputeHash(Encoding.UTF8.GetBytes(a)), y = h.ComputeHash(Encoding.UTF8.GetBytes(b)); int d = 0; for (int i = 0; i < x.Length; i++) d |= x[i] ^ y[i]; return d == 0; } }
    static string H(string s) { return WebUtility.HtmlEncode(s); }
    static readonly string[] Rows = { "Striker: max. Bälle", "Striker: Timing", "Abwehr: Timing", "Items durch Fouls", "Items durch Schüsse", "Items: Dauer", "Items: Stärke", "Fähigkeiten: Dauer" };
    static readonly string[][] Vals = { new[] { "2", "3", "4", "5", "6" }, new[] { "Sehr leicht", "Leicht", "Normal", "Schwer", "Extrem" }, new[] { "Sehr leicht", "Leicht", "Normal", "Schwer", "Extrem" }, new[] { "Sehr selten", "Selten", "Normal", "Oft", "Sehr oft" }, new[] { "Nie", "Selten", "Normal", "Oft", "Doppelt" }, Pct, Pct, Pct };
    static string[] Pct { get { return new[] { "50 %", "75 %", "100 %", "150 %", "200 %" }; } }
    static int topLobby;   // highest number given so far: an old form must not hit a new lobby
    static object Named(Lobby l) { return l.id == 0 && l.name == "Offener Bereich" ? (object)Mk(l.name) : l.name; }   // for the book: read in the language of the reader
    static string Title(Lobby l) { return l.id == 0 && l.name == "Offener Bereich" ? T("Offener Bereich") : l.name; }

    static bool IsWeb(string head) { return head.IndexOf("\nuser-agent: mozilla", StringComparison.OrdinalIgnoreCase) >= 0; }
    static readonly Dictionary<IPAddress, Guest> webAsked = new Dictionary<IPAddress, Guest>();
    static string Line1(string head, string name) { foreach (string l in head.Split('\n')) if (l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return l.Substring(name.Length + 1).Trim(); return ""; }
    // inside: comes in on the port that is not open to the outside, by way of the encryption (which says for whom) or of a tunnel
    static void Web(NetworkStream s, string head, byte[] body, IPAddress from, bool inside)
    {
        string[] first = head.Split('\n')[0].Trim().Split(' '), url = first[1].Split(new[] { '?' }, 2); bool post = first[0] == "POST", quiet = Line1(head, "x-live") == "1", tls = false; string path = url[0], cookie = "", mine = "", extra = "", go = null, page = null, type = "text/html"; int status = 200;
        if (inside) { IPAddress far1; if (IPAddress.TryParse(Line1(head, "x-forwarded-for").Split(',').Last().Trim(), out far1)) from = far1.AddressFamily == AddressFamily.InterNetwork ? far1 : Known(far1); tls = Line1(head, "x-forwarded-proto") == "https"; }
        foreach (string c in Line1(head, "cookie").Split(';')) if (c.Trim().StartsWith("s=")) cookie = c.Trim().Substring(2); else if (c.Trim().StartsWith("l=")) mine = c.Trim().Substring(2); lang = Tongue(mine, Line1(head, "accept-language"));
        bool open = inner == 0 || inside;   // may one log in here at all?
        Session me = null; if (open) lock (sessions) { foreach (string x in sessions.Where(y => y.Value.until < DateTime.UtcNow).Select(y => y.Key).ToArray()) sessions.Remove(x); sessions.TryGetValue(cookie, out me); }
        var f = new Dictionary<string, string>(); foreach (string kv in (post ? Encoding.ASCII.GetString(body) : url.Length > 1 ? url[1] : "").Split('&')) { int i = kv.IndexOf('='); if (i > 0) f[kv.Substring(0, i)] = WebUtility.UrlDecode(kv.Substring(i + 1)); }
        Func<string, string> v = k => f.ContainsKey(k) ? f[k].Trim() : ""; int id; bool ok = int.TryParse(v("id"), out id), master = me != null && me.Master;
        if (Often(webAsked, from, Home(from) ? 6000 : 600, 1)) { status = 429; page = T("Zu viele Anfragen. Bitte eine Minute warten."); }
        else if (!inside && domain != "") go = "https://" + domain + (post || !path.StartsWith("/") ? "/" : path);
        else if (path == "/sprache") { int n = Array.IndexOf(Tongues, v("l")); if (n >= 0) extra = "Set-Cookie: l=" + Tongues[n] + "; Path=/; Max-Age=31536000; SameSite=Lax\r\n"; go = System.Text.RegularExpressions.Regex.IsMatch(v("zu"), @"\A/([a-z0-9][a-z0-9/-]*)?\z") ? v("zu") : "/"; }
        else if (!open && (path == "/login" || path == "/anmelden")) page = Page(T("Anmelden"), "<section class='card slim'><p>" + T("Auf diesem Weg wäre dein Passwort unverschlüsselt. Die Anmeldung ist hier deshalb gesperrt.") + "</p><p class=dim>" + T("Der Betreiber des Servers findet in der Anleitung LIESMICH-VPS.txt zwei sichere Wege: über einen Domainnamen mit Verschlüsselung oder über einen Tunnel.") + "</p></section>", null, 0, "in");
        else if (post && path == "/login")
        {
            int wait; Session n = null; lock (signing) { wait = Blocked(from); if (wait == 0) { n = SignIn(v("p")); if (n == null) { Missed(from); wait = Blocked(from); } } }   // one after the other: many at once would get more than five tries
            if (wait > 0) page = Page(T("Zu viele Versuche"), "<p>" + T("Von deiner Adresse kam zu oft ein falsches Passwort. In {0} Minuten geht es wieder.", wait) + "</p>" + Back, me, 0, "in");
            else if (n == null) page = Page(T("Anmelden"), "<p class=bad>" + T("Das Passwort stimmt nicht.") + "</p>" + LoginForm, me, 0, "in");
            else { string key = Secret(); n.form = Secret(); n.until = DateTime.UtcNow.AddHours(12); lock (sessions) { if (sessions.Count > 1000) sessions.Remove(sessions.OrderBy(x => x.Value.until).First().Key); sessions[key] = n; } Act(n, "Angemeldet von {0}", from); extra = "Set-Cookie: s=" + key + "; Path=/; HttpOnly; SameSite=Strict" + (tls ? "; Secure" : "") + "\r\n"; go = "/"; }
        }
        else if (post)
        {
            if (me == null) go = "/anmelden"; else if (!Equal(v("form"), me.form)) { status = 403; page = Page(T("Nicht möglich"), "<p>" + T("Bitte die Seite neu laden.") + "</p>" + Back, me, 0); }
            else if (path == "/abmelden") { lock (sessions) sessions.Remove(cookie); Act(me, "Abgemeldet"); go = "/"; }
            else if (path == "/speichern") { string err = Save(v, f, me, ref id); if (err == null) { go = "/live/" + id; me.flash = "<p>" + T("Gespeichert. Neue Werte gelten für jeden Spieler ab seiner nächsten Anmeldung.") + "</p>"; } else page = Page(T("Nicht gespeichert"), "<p class=bad>" + H(err) + "</p><p>" + T("Mit „Zurück“ im Browser kommst du wieder zu deinen Eingaben.") + "</p>", me, 0); }
            else if (path == "/spieler") { AdminPost(v, me); int z; go = v("zu") == "schutz" ? "/schutz" : int.TryParse(v("zu"), out z) && z >= 0 ? "/lobby/" + z + "/spieler" : "/spieler"; }
            else if (path == "/turnier") { CupPost(v, me); go = "/lobby/" + (ok ? id : 0) + "/turnier"; }
            else if (path == "/verlauf") { HallPost(v, me); go = "/verlauf"; }
            else if (path == "/einstellungen" && master) { SetPost(v, me, cookie); go = path; } else if (path == "/einstellungen/seite" && master) { page = SheetPost(v, me, out go); if (page != null) go = null; }
            else if (path == "/zuruecksetzen") { Lobby l; lock (lk) if (v("sicher") == "1" && ok && lobbies.TryGetValue(id, out l)) { ResetRank(l); Act(me, "Rangliste von „{0}“ zurückgesetzt", Named(l)); me.flash = "<p>" + T("Die Rangliste beginnt von vorn.") + "</p>"; } go = "/live/" + (ok ? id : 0); }
            else if (path == "/loeschen") { Lobby l; lock (lk) if (v("sicher") == "1" && ok && id != 0 && lobbies.TryGetValue(id, out l)) { topLobby = Math.Max(topLobby, id); lobbies.Remove(id); bans.RemoveAll(x => x.lobby == id); lock (ranks) foreach (string k in ranks.Where(x => x.Value.lobby == id).Select(x => x.Key).ToArray()) ranks.Remove(k); lock (online) foreach (var p in online.Values.Where(x => x.lobby == id)) p.lobby = -1; dirty = true; Act(me, "Lobby „{0}“ ({1}) gelöscht", l.name, l.code); me.flash = "<p>" + T("„{0}“ ist gelöscht.", H(l.name)) + "</p>"; } go = "/"; }
        }
        else if (path == "/live.js") { page = Script; type = "text/javascript"; }
        else if (path == "/") page = Page(T("Lobbys"), List(me), me, 8, "home", 1, me != null ? "<a class=btn href='/neu'>" + T("Neue Lobby") + "</a>" : "", quiet);
        else if (path == "/anmelden") { if (me != null) go = "/"; else page = Page(T("Anmelden"), LoginForm, me, 0, "in"); }
        else if (path.StartsWith("/live/") || path.StartsWith("/lobby/") && me != null)
        {
            string[] a = path.Split('/'); string part = a[1] == "live" ? "" : a.Length > 3 ? a[3] : "regeln"; Lobby l = null; lock (lk) if (int.TryParse(a[2], out id) && lobbies.TryGetValue(id, out l) && (l.tree || me != null))
                {
                    string tabs = Tabs(l, me, part), name = Title(l); if (part == "") page = Page(name, tabs, me, 5, "home", 2, Seats(l, Count(l.id, 0)), quiet, LivePage(l), true); else if (part == "regeln") page = Page(name, tabs + Form(l, me), me, 0, "home", lobby: true);
                    else if (part == "turnier" && l.cup != null) page = Page(name, tabs + Steer(l, me), me, 0, "home", 2, lobby: true); else if (part == "spieler") page = Page(name, tabs + InLobby(l, me), me, 0, "home", lobby: true);
                }
        }
        else if (path.StartsWith("/seite/") && int.TryParse(path.Substring(7), out id)) page = SheetPage(id, me);
        else if (path == "/verlauf") page = Page(T("Ruhmeshalle"), HallPage(me), me, 0, "verlauf", 1);
        else if (path.StartsWith("/verlauf/") && int.TryParse(path.Substring(9), out id)) page = PastPage(id, me);
        else if (me == null && (path == "/spieler" || path == "/neu" || path == "/schutz" || path == "/protokoll" || path.StartsWith("/einstellungen") || path.StartsWith("/lobby/"))) go = "/anmelden";
        else if (path == "/neu") page = Page(T("Neue Lobby"), Form(new Lobby { id = -1, max = 0, name = "", series = 1, open = false, lost = 1, wait = 10, first = 2 }, me), me, 0, "home");
        else if (path == "/spieler") page = Page(T("Spieler"), AdminPage(me), me, 0, "spieler");
        else if (path == "/schutz") page = Page(T("Cheat-Schutz"), GuardPage(me), me, 0, "schutz");
        else if (path == "/protokoll" && master) { int ab; int.TryParse(v("ab"), out ab); page = Page(T("Protokoll"), BookPage(v("wer"), ab), me, 0, "protokoll"); }
        else if (path == "/einstellungen" && master) page = Page(T("Einstellungen"), SetPage(me), me, 0, "einstellungen"); else if ((path.StartsWith("/einstellungen/seite/") || path == "/einstellungen/link/neu") && master) page = SheetForm(path, me);
        if (page == null && go == null) { status = 404; page = Page(T("Nicht gefunden"), "<p>" + T("Diese Seite gibt es nicht, oder sie ist nicht öffentlich.") + "</p>" + Back, me, 0); }
        if (go == null) page = page.Replace("@@HERE@@", System.Text.RegularExpressions.Regex.IsMatch(path, @"\A/[a-z0-9/-]*\z") && !post ? path : "/");
        var o = Encoding.UTF8.GetBytes(page ?? ""); var h = Encoding.ASCII.GetBytes("HTTP/1.0 " + (go != null ? "303 See Other\r\nLocation: " + go : status + " OK") + "\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Length: " + o.Length + "\r\n" + extra + (tls ? "Strict-Transport-Security: max-age=31536000\r\n" : "") + "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: same-origin\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'\r\nConnection: close\r\n\r\n");
        s.Write(h, 0, h.Length); s.Write(o, 0, o.Length); s.Flush();
    }
    // the part of a page that changes comes again every few seconds; where somebody has scrolled to stays
    const string Script = "(function(){var box=document.getElementById('live'),say=document.getElementById('state');if(!box||!window.fetch)return;setInterval(function(){if(document.hidden)return;fetch(location.pathname,{headers:{'X-Live':'1'},credentials:'same-origin'}).then(function(r){if(!r.ok)throw 0;return r.text()}).then(function(t){var d=new DOMParser().parseFromString(t,'text/html'),n=d.getElementById('live'),c=d.getElementById('count'),e=document.getElementById('count');if(!n)throw 0;if(c&&e)e.textContent=c.textContent;if(n.innerHTML!==box.innerHTML){var x=[].map.call(box.querySelectorAll('.wide'),function(w){return w.scrollLeft});box.innerHTML=n.innerHTML;[].forEach.call(box.querySelectorAll('.wide'),function(w,i){w.scrollLeft=x[i]||0})}say.textContent=say.getAttribute('data-ok')}).catch(function(){say.textContent=say.getAttribute('data-bad')})},box.getAttribute('data-s')*1000)})();";
    static string Back { get { return "<p><a href='/'>" + T("Zurück zur Übersicht") + "</a></p>"; } }
    static string LoginForm { get { return "<form method=post action='/login' class='card slim'><label>" + T("Passwort") + "<input type=password name=p autofocus required autocomplete=current-password></label><button>" + T("Anmelden") + "</button><p class=dim>" + T(hidden ? "Für den Admin steht es nach dem ersten Start im Log des Servers und immer in der Datei Strikers-Passwort.txt. Moderatoren bekommen ihres vom Admin." : "Für den Admin steht es im Fenster des Servers und in der Datei Strikers-Passwort.txt. Moderatoren bekommen ihres vom Admin.") + "</p></form>"; } }
    // what can be set, in words, to write down what somebody has changed: name and value
    static Msg[][] Facts(Lobby l)
    {
        Func<string, object, Msg[]> f = (n, x) => new[] { Mk(n), x as Msg ?? Mk("{0}", x) }; Func<bool, Msg> yes = x => Mk(x ? "ja" : "nein");
        return new[] { f("Name", l.name), f("Code", l.code), f("Code öffentlich", yes(l.open)), f("Spielstände öffentlich", yes(l.tree)), f("Art", l.cup != null ? Mk("Turnier mit {0}", l.max) : Mk("Rangliste")), f("Plätze", l.max > 0 ? (object)l.max : Mk("unbegrenzt")), f("Mit Freilosen", yes(l.part)), f("Spiele pro Begegnung", l.series), f("Kapitän zuerst", Mk(First[l.first])), f("Bei Abbruch", Mk(Lost[l.lost])), f("Wartezeit in Minuten", l.wait), f("Rangliste neu", l.days > 0 ? Mk("alle {0} Tage", l.days) : Mk("nie")) }.Concat(Enumerable.Range(0, 8).Select(i => f(Rows[i], Mk(Vals[i][l.lev[i]])))).ToArray();
    }
    static string Save(Func<string, string> v, Dictionary<string, string> f, Session me, ref int id)
    {
        int max; if (!int.TryParse(v("id"), out id) || !int.TryParse(v("max"), out max) || max < 0 || max > 100000) return T("Die Zahl der Plätze stimmt nicht. 0 heißt unbegrenzt."); string name = new string(v("name").Where(c => !char.IsControl(c)).ToArray()), code = v("code").ToUpperInvariant();
        var lev = new int[8]; for (int i = 0; i < 8; i++) if (!int.TryParse(v("b" + i), out lev[i]) || lev[i] < 0 || lev[i] > 4) return T("Ein Balance-Wert fehlt."); int series, days; if (!int.TryParse(v("series"), out series) || series < 1 || series > 9 || series % 2 == 0) return T("Die Zahl der Spiele fehlt."); if (!int.TryParse(v("days") == "" ? "0" : v("days"), out days) || days < 0 || days > 366) return T("Die Laufzeit der Rangliste muss zwischen 0 und 366 Tagen liegen."); int lost, wait, first; if (!int.TryParse(v("lost") == "" ? "0" : v("lost"), out lost) || lost < 0 || lost > 2 || !int.TryParse(v("wait") == "" ? "0" : v("wait"), out wait) || wait < 0 || wait > 1440 || !int.TryParse(v("first") == "" ? "0" : v("first"), out first) || first < 0 || first > 2) return T("Eine Regel fehlt. Die Wartezeit darf bis zu 1440 Minuten lang sein.");
        lock (lk)
        {
            int no = id; Lobby l; if (lobbies.TryGetValue(no, out l) && l.cup != null && l.cup.phase == 1 && (l.series != series || v("art") != "turnier" || v("seats") != l.max.ToString())) return T("Das Turnier läuft. Art, Teilnehmer und Spiele pro Begegnung lassen sich erst nach dem Ende ändern, oder nach „Neues Turnier“."); var was = l == null ? null : Facts(l); int before = l == null ? 0 : l.max;
            Action<Lobby> rest = x => { x.lev = lev; x.series = series; x.first = first; x.tree = v("tree") == "1"; if (days != x.days) { x.days = days; x.next = DateTime.Today.AddDays(days); } dirty = true; };
            Action<Lobby> tell = x => { var now = Facts(x); if (was == null) { Act(me, "Lobby „{0}“ ({1}) angelegt, {2}", x.name, x.code, now[4][1]); return; } var d = Enumerable.Range(0, now.Length).Where(i => Pack(now[i][1]) != Pack(was[i][1])).Select(i => (object)Mk("{0}: {1} → {2}", now[i][0], was[i][1], now[i][1])).ToArray(); if (d.Length > 0) Act(me, "Lobby „{0}“ geändert. {1}", Named(x), Mk("+", d)); };
            if (no == 0) { rest(lobbies[0]); tell(lobbies[0]); return null; }
            if (name.Length < 1 || name.Length > 40) return T("Der Name braucht 1 bis 40 Zeichen."); if (code == "") do code = Rand(4, "ABCDEFGHJKLMNPQRSTUVWXYZ"); while (lobbies.Values.Any(x => x.code == code));
            bool cup = v("art") == "turnier"; if (cup && (!int.TryParse(v("seats"), out max) || !Sizes.Contains(max))) return T("Die Zahl der Teilnehmer fehlt.");
            if (code.Length != 4 || code.Any(c => !(c >= 'A' && c <= 'Z' || c >= '0' && c <= '9'))) return T("Der Code braucht genau vier Zeichen, nur A bis Z und Ziffern."); if (lobbies.Values.Any(x => x.id != no && x.code == code)) return T("Diesen Code hat schon eine andere Lobby.");
            if (no < 0) { if (lobbies.Count > MaxLobbies) return T("Es gibt schon zu viele Lobbys."); no = topLobby = Math.Max(topLobby, lobbies.Keys.Max()) + 1; lobbies[no] = new Lobby { id = no }; } if (!lobbies.TryGetValue(no, out l)) return T("Diese Lobby gibt es nicht mehr.");
            l.name = name; l.code = code; l.max = max; l.open = v("open") == "1"; l.part = v("part") == "1"; l.lost = lost; l.wait = wait; rest(l); if (!cup) l.cup = null; else if (l.cup == null || before != max) l.cup = new Cup(max); id = no; tell(l); return null;
        }
    }
    static readonly string[] First = { "wer weniger Punkte hat (Original)", "wer mehr Punkte hat", "der Zufall entscheidet" }, Lost = { "Das Match wird wiederholt, sobald beide wieder bereit sind", "Wer das Match verlässt, ist raus, der Gegner kommt weiter", "Wer beim Abbruch führt, kommt weiter, bei Gleichstand wird wiederholt" };
    static string Up(string s) { return s == "" ? s : char.ToUpper(s[0]) + s.Substring(1); }
    static string Rules(Lobby l)
    {
        Func<string, string, string> row = (n, x) => "<dt>" + T(n) + "<dd>" + x; var b = new StringBuilder("<dl>" + row("Begegnung", l.series == 1 ? T("Ein Spiel, kein Rückspiel") : T("Bis zu {0} Spiele, {1} Siege nötig", l.series, l.series / 2 + 1)) + row("Kapitän zuerst", Up(T(First[l.first]))));
        if (l.cup != null) b.Append(row("Bei Abbruch", T(Lost[l.lost])) + (l.wait > 0 ? row("Wartezeit", T("Wer nach {0} Min. nicht bereit ist, verliert", l.wait)) : "") + (l.part ? row("Teilnehmer", T("Startet auch mit weniger als {0} Spielern, dann mit Freilosen", l.max)) : ""));
        else if (l.days > 0) b.Append(row("Rangliste", T("Beginnt neu am {0} um Mitternacht, dann alle {1} Tage", Day(l.next), l.days)));
        var ch = Enumerable.Range(0, 8).Where(i => l.lev[i] != Normal[i]).Select(i => T(Rows[i]) + Sep + "<b>" + T(Vals[i][l.lev[i]]) + "</b>").ToArray(); return b + row("Balance", ch.Length == 0 ? T("Wie im Original") : string.Join("<br>", ch)) + "</dl>";
    }
    static string Now(Lobby l) { var g = Playing(l.id); return g.Count == 0 ? "" : "<ul class=games>" + string.Concat(g.Select(x => "<li><span>" + H(NameNow(x[0])) + "</span><b>" + x[2] + " : " + x[3] + "</b><span>" + H(NameNow(x[1])) + "</span></li>")) + "</ul>"; }
    static string Ranking(Lobby l) { var tab = Table(l.id, 0).ToArray(); int n = 0; return tab.Length == 0 ? "<p class=dim>" + T("Noch hat hier niemand gespielt.") + "</p>" : "<div class=wide><table><tr><th>#<th>" + T("Spieler") + "<th>" + T("Punkte") + "<th>" + T("Siege") + "<th>" + T("Spiele") + "</tr>" + string.Concat(tab.Take(50).Select(x => "<tr" + (n < 3 ? " class=top3" : "") + "><td>" + ++n + "<td>" + H(NameOf(x)) + "<td>" + x.score + "<td>" + Num(x, 4) + "<td>" + (Num(x, 4) + Num(x, 8)) + "</tr>")) + "</table></div>"; }
    static string SeatsText(Lobby l, int here) { return l.max > 0 ? T("{0} / {1} Spieler", here, l.max) : here == 1 ? T("1 Spieler") : T("{0} Spieler", here); }
    static string Seats(Lobby l, int here) { return "<span id=count class=seats>" + SeatsText(l, here) + "</span>"; }
    static string CodeOf(Lobby l, bool staff) { return l.id == 0 ? "<p>" + T("Ohne Lobby-Code") + "</p>" : !l.open && !staff ? "<p class=dim>" + T("Nur mit Code. Den gibt es beim Veranstalter.") + "</p>" : "<p>" + T("Lobby-Code") + " <b class=code>" + l.code + "</b>" + (l.open ? "" : " <span class=dim>(" + T("nicht öffentlich") + ")</span>") + "</p>"; }
    static string LastDay(string s) { DateTime d; return s.Length > 10 && DateTime.TryParseExact(s.Substring(0, 10), "dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d) ? Day(d) + s.Substring(10) : s; }
    static string LastRound(Lobby l) { return l.last == "" ? "" : "<p class=dim>" + T("Letzte Runde, {0}", H(LastDay(l.last))) + "</p>"; }
    // the lobbies in short, one card each; everything else is on their own pages
    static string List(Session me)
    {
        bool staff = me != null; var b = new StringBuilder("<div class=cards>"); lock (lk) foreach (var l in lobbies.Values.OrderBy(x => x.id == 0 ? 2 : x.open ? 0 : 1).ThenBy(x => x.id))
            {
                bool see = l.tree || staff; int here = Count(l.id, 0); var c = l.cup; string to = "/live/" + l.id, name = H(Title(l)), how = c == null ? "" : T(c.phase == 0 ? "offen" : c.phase == 2 ? "beendet" : "läuft");
                b.Append("<section class=card><div class=top><h2>" + (see ? "<a href='" + to + "'>" + name + "</a>" : name) + "</h2><span class=seats>" + SeatsText(l, here) + "</span></div><p class=tags><span class=tag>" + T(c == null ? "Rangliste" : "Turnier") + "</span>" + (how == "" ? "" : "<span class='tag" + (c.phase == 1 ? " on" : "") + "'>" + how + "</span>") + (staff && !l.tree ? "<span class=tag>" + T("nur für euch sichtbar") + "</span>" : "") + "</p>" + CodeOf(l, staff));
                if (see)
                {
                    if (c != null) b.Append("<p>" + (c.phase == 0 ? Waiting(l, here) : c.phase == 2 ? T("Turniersieger") + Sep + "<b>" + H(c.Best) + "</b>" : T("Gerade") + Sep + "" + RoundNow(c)) + "</p>");
                    else { var tab = Table(l.id, 0).Take(3).ToArray(); if (tab.Length > 0) b.Append("<p>" + T("Vorne") + Sep + "" + string.Join(", ", tab.Select((x, i) => i + 1 + ". " + H(NameOf(x)))) + "</p>"); b.Append(LastRound(l)); }
                    b.Append(Now(l) + "<p class=links><a href='" + to + "'>" + T(c != null ? "Turnierbaum ansehen" : "Rangliste ansehen") + "</a>" + (staff ? "<a href='/lobby/" + l.id + (c != null ? "/turnier" : "") + "'>" + T("Verwalten") + "</a>" : "") + "</p>");
                }
                b.Append("</section>");
            }
        return b + "</div><p class=dim>" + T("Mitspielen: im Spiel auf „Wähle ein Mii“ das Steuerkreuz drücken, Adresse und Lobby-Code eingeben und dann anmelden.") + "</p>";
    }
    static string Tabs(Lobby l, Session me, string now)
    {
        if (me == null) return ""; Func<string, string, string> t = (part, text) => "<a href='" + (part == "" ? "/live/" + l.id : "/lobby/" + l.id + (part == "regeln" ? "" : "/" + part)) + "'" + (part == now ? " aria-current=page" : "") + ">" + T(text) + "</a>";
        return "<nav class=tabs aria-label='" + H(T("Diese Lobby")) + "'>" + t("", l.cup != null ? "Turnierbaum" : "Rangliste") + (l.cup != null ? t("turnier", "Turnier leiten") : "") + t("spieler", "Spieler") + t("regeln", "Regeln und Name") + "</nav>";
    }
    static string LivePage(Lobby l)
    {
        string[] here; lock (online) here = online.Values.Where(x => x.lobby == l.id).Select(x => x.name).OrderBy(x => x).ToArray(); bool run = l.cup != null && l.cup.phase == 1;
        return "<section class=card>" + (run ? "" : Now(l)) + (l.cup != null ? CupPage(l) : Ranking(l)) + "</section><div class=cards><section class=card><h2>" + T("Mitspielen") + "</h2>" + CodeOf(l, false) + Rules(l) + "</section><section class=card><h2>" + T("Gerade da") + "</h2>" + (here.Length == 0 ? "<p class=dim>" + T("Niemand.") + "</p>" : "<p class=tags>" + string.Concat(here.Take(80).Select(x => "<span class=tag>" + H(x) + "</span>")) + (here.Length > 80 ? " " + T("und {0} weitere", here.Length - 80) : "") + "</p>") + LastRound(l) + "</section></div>";
    }
    static string InLobby(Lobby l, Session me) { return "<section class=card><h2>" + T("Gerade da") + "</h2>" + Players(me, l.id) + "<p class=dim>" + T("Wer rausgeworfen wird, kann nach einer Minute wiederkommen.") + (l.cup != null ? " " + T("Wer im laufenden Turnier gebannt wird, ist raus, der Gegner kommt weiter.") : "") + "</p></section>" + (l.id > 0 ? "<section class=card><h2>" + T("Aus dieser Lobby gebannt") + "</h2>" + Banned(me, l.id) + "</section>" : "") + "<p class=dim><a href='/spieler'>" + T("Alle Spieler und Banns für den ganzen Server") + "</a></p>"; }
    static string Pick(string name, int now, string[] t) { return "<select name=" + name + ">" + string.Concat(t.Select((x, i) => "<option value=" + i + (now == i ? " selected" : "") + ">" + Up(T(x)))) + "</select>"; }
    static string Form(Lobby l, Session me)
    {
        string hid = "<input type=hidden name=form value='" + me.form + "'><input type=hidden name=id value='" + l.id + "'>"; Func<bool, string> on = x => x ? " checked" : ""; var b = new StringBuilder("<form method=post action='/speichern' class=card>" + hid);
        if (l.id == 0) b.Append("<input type=hidden name=max value=0>"); else b.Append("<h2>" + T("Name und Zugang") + "</h2><div class=grid><label>" + T("Name") + "<input name=name maxlength=40 required value='" + H(l.name) + "'></label><label>" + T("Code, vier Zeichen") + "<input name=code maxlength=4 pattern='[A-Za-z0-9]{4}' placeholder='" + H(T("leer lassen: zufällig")) + "' value='" + l.code + "'></label></div><label class=check><input type=checkbox name=open value=1" + on(l.open) + "> " + T("Code öffentlich auf der Übersicht zeigen") + "</label>");
        b.Append("<label class=check><input type=checkbox name=tree value=1" + on(l.tree) + "> " + T("Spieler, Spielstände und Rangliste oder Turnierbaum öffentlich zeigen. Ohne Haken sehen sie nur Admin und Moderatoren") + "</label>");
        if (l.id != 0) b.Append("<h2>" + T("Art der Lobby") + "</h2><fieldset><label class=check><input type=radio name=art value=liste" + on(l.cup == null) + "> <b>" + T("Rangliste") + "</b>: " + T("alle spielen beliebig oft gegeneinander") + "</label><label>" + T("Plätze, 0 = unbegrenzt") + "<input name=max type=number min=0 max=100000 value='" + (l.cup == null ? l.max : 0) + "'></label></fieldset><fieldset><label class=check><input type=radio name=art value=turnier" + on(l.cup != null) + "> <b>" + T("Turnier") + "</b>: " + T("ausgelost, wer verliert, ist raus") + "</label><div class=grid><label>" + T("Teilnehmer") + "<select name=seats>" + string.Concat(Sizes.Select(k => "<option value=" + k + ((l.cup == null ? 8 : l.max) == k ? " selected" : "") + ">" + T("{0} Spieler", k))) + "</select></label><label>" + T("Nicht bereit nach … Minuten verliert, 0 = nie") + "<input name=wait type=number min=0 max=1440 value='" + l.wait + "'></label></div><label class=check><input type=checkbox name=part value=1" + on(l.part) + "> " + T("Auch mit weniger Spielern starten: Sobald mindestens 3 da sind und alle Anwesenden „Bereit“ drücken, wird ausgelost. Fehlende Plätze werden zu Freilosen") + "</label><label>" + T("Wenn ein Spieler im Match die Verbindung verliert oder geht") + Pick("lost", l.lost, Lost) + "</label></fieldset>");
        b.Append("<h2>" + T("Spielregeln") + "</h2><div class=grid><label>" + T("Spiele pro Begegnung") + "<select name=series>" + string.Concat(new[] { 1, 3, 5, 7, 9 }.Select(k => "<option value=" + k + (l.series == k ? " selected" : "") + ">" + (k == 1 ? T("1 Spiel, kein Rückspiel") : T("bis zu {0} Spiele", k) + (k == 3 ? " (Original)" : "")))) + "</select></label><label>" + T("Den Kapitän wählt zuerst") + Pick("first", l.first, First) + "</label><label>" + T("Rangliste neu alle … Tage, 0 = nie") + "<input name=days type=number min=0 max=366 value='" + l.days + "'></label></div>");
        b.Append("<h2>" + T("Balance") + "</h2><div class=grid>"); for (int i = 0; i < 8; i++) b.Append("<label>" + T(Rows[i]) + "<select name=b" + i + ">" + string.Concat(Enumerable.Range(0, 5).Select(k => "<option value=" + k + (l.lev[i] == k ? " selected" : "") + ">" + T(Vals[i][k]) + (Normal[i] == k ? " (Original)" : ""))) + "</select></label>");
        b.Append("</div><p class=dim>" + T("Neue Werte gelten für jeden Spieler ab seiner nächsten Anmeldung. In einem Match zählen die Werte des Spielers, der es eröffnet hat, für beide.") + "</p><button>" + T("Speichern") + "</button> <a href='" + (l.id < 0 ? "/" : "/live/" + l.id) + "'>" + T("Abbrechen") + "</a></form>");
        if (l.id >= 0 && l.cup == null) b.Append("<form method=post action='/zuruecksetzen' class=card>" + hid + "<h2>" + T("Rangliste zurücksetzen") + "</h2><label class=check><input type=checkbox name=sicher value=1 required> " + T("Rangliste jetzt auf null setzen. Die ersten drei bleiben als „Letzte Runde“ stehen, alles andere ist weg") + "</label><button class=red>" + T("Zurücksetzen") + "</button></form>");
        if (l.id > 0) b.Append("<form method=post action='/loeschen' class=card>" + hid + "<h2>" + T("Lobby löschen") + "</h2><label class=check><input type=checkbox name=sicher value=1 required> " + T("Lobby samt Rangliste endgültig löschen") + "</label><button class=red>" + T("Löschen") + "</button></form>"); return b.ToString();
    }
    // tab: which part of the menu; wide 1 cards, 2 bracket; live: the part that comes again every "again" seconds, without it the whole body
    static string Page(string title, string body, Session me, int again, string tab = "", int wide = 0, string right = "", bool quiet = false, string live = null, bool lobby = false, string up = null)
    {
        string name, note = ""; lock (lk) name = site; if (me != null && !quiet && me.flash != "") { note = "<div class=note role=status>" + me.flash + "</div>"; me.flash = ""; } if (again > 0) body = (live == null ? "" : body) + "<div id=live data-s=" + again + ">" + (live ?? body) + "</div><p class=dim id=state data-ok='" + H(T("Aktualisiert sich von selbst.")) + "' data-bad='" + H(T("Der Server antwortet gerade nicht. Neuer Versuch läuft.")) + "'>" + T("Aktualisiert sich von selbst.") + "</p>";
        Func<string, string, string, string> nav = (id, to, text) => "<a href='" + to + "'" + (id == tab ? " aria-current=page" : "") + ">" + T(text) + "</a>"; if (lobby) up = "<a href='/'>← " + T("Alle Lobbys") + "</a>";
        return "<!DOCTYPE html><html lang=" + Tongues[lang] + "><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'>" + (again > 0 ? "<noscript><meta http-equiv=refresh content=" + again + "></noscript><script src='/live.js' defer></script>" : "") + "<title>" + H(title) + " · " + H(name) + "</title><style>" + Css + SheetCss + "</style></head><body><header class='bar" + (me == null ? "" : " me") + "'><div class=in><a class=brand href='/'>" + H(name) + "</a><nav class=menu aria-label='" + H(T("Hauptmenü")) + "'>" + nav("home", "/", "Lobbys") + nav("verlauf", "/verlauf", "Ruhmeshalle") + SheetNav(tab) + (me == null ? "" : nav("spieler", "/spieler", "Spieler") + nav("schutz", "/schutz", "Cheat-Schutz") + (me.Master ? nav("protokoll", "/protokoll", "Protokoll") + nav("einstellungen", "/einstellungen", "Einstellungen") : "")) + "</nav><details class=lang><summary>" + TongueNames[lang] + "</summary><div>" + string.Concat(Tongues.Select((x, i) => "<a href='/sprache?l=" + x + "&amp;zu=@@HERE@@' lang=" + x + (i == lang ? " aria-current=true" : "") + ">" + TongueNames[i] + "</a>")) + "</div></details>" +
            (me == null ? "<a class=acct href='/anmelden'" + (tab == "in" ? " aria-current=page" : "") + ">" + T("Anmelden") + "</a>" : "<form method=post action='/abmelden' class=acct><input type=hidden name=form value='" + me.form + "'><span>" + H(me.name) + "</span><button class=quiet>" + T("Abmelden") + "</button></form>") + "</div></header><main class=w" + wide + ">" + note + (up != null ? "<p class=crumb>" + up + "</p>" : "") + "<div class='top head'><h1>" + H(title) + "</h1>" + right + "</div>" + body + "</main>" + Foot() + "</body></html>";
    }
    const string Css = ":root{color-scheme:light dark;--bg:#eef3f4;--card:#fff;--in:#f4f8f9;--ink:#16252b;--dim:#566970;--line:#c5d2d6;--join:#93a7ae;--main:#a83c00;--on:#fff;--bar:#17323c}@media(prefers-color-scheme:dark){:root{--bg:#10191d;--card:#1a272c;--in:#141f23;--ink:#e8f0f2;--dim:#9db0b7;--line:#33454c;--join:#5b727b;--main:#ffb27a;--on:#2a1200;--bar:#0b1215}}" +
        "*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:16px/1.5 system-ui,sans-serif}a{color:var(--main)}h1{font-size:1.6rem;line-height:1.25;margin:0;overflow-wrap:anywhere}h2{font-size:1.15rem;margin:0 0 .5em;overflow-wrap:anywhere}h3{font-size:1rem;margin:1.2em 0 .3em}p{margin:.6em 0}main{max-width:1200px;margin:0 auto;padding:20px 16px 40px}.w0>.card,.w0>.note{max-width:820px}.dim{color:var(--dim)}.bad{color:var(--main);font-weight:600}:focus-visible{outline:2px solid var(--main);outline-offset:2px}" +
        ".bar{background:var(--bar);color:#fff;border-bottom:3px solid #e8762c}.bar .in{max-width:1200px;margin:0 auto;padding:0 16px;display:flex;flex-wrap:wrap;align-items:center;column-gap:24px}.bar a{color:#fff;text-decoration:none}.brand{font-weight:700;font-size:1.1rem;padding:12px 0;overflow-wrap:anywhere}.menu{display:flex;flex-wrap:wrap;flex:1}.lang{position:relative}.lang summary{list-style:none;cursor:pointer;padding:12px 4px}.lang summary::-webkit-details-marker{display:none}.lang summary::after{content:' ▾'}.lang div{position:absolute;right:0;z-index:5;background:var(--bar);border:1px solid #ffffff66;border-radius:8px;overflow:hidden;min-width:9em}.lang div a{display:block;padding:8px 14px}.lang div a:hover{background:#ffffff1a}.lang div a[aria-current]{font-weight:600}.menu a,a.acct{padding:12px;border-bottom:3px solid transparent;margin-bottom:-3px}.menu a:hover,a.acct:hover{background:#ffffff1a}.menu a[aria-current],a.acct[aria-current]{border-color:#fff;font-weight:600}.acct{margin-left:auto}form.acct{display:flex;align-items:center;gap:10px;padding:6px 0}form.acct button{color:#fff;border-color:#ffffff66}.bar :focus-visible{outline-color:#fff;outline-offset:-3px}@media(max-width:760px){.menu{order:3;flex-basis:100%;margin:0 -10px}.menu a{padding:6px 10px 8px}.brand{flex:1;padding:10px 0}.me .brand{flex-basis:60%}.me form.acct{max-width:100%}form.acct span{overflow-wrap:anywhere}}" +
        "footer{max-width:1200px;margin:0 auto;padding:16px 16px 28px;color:var(--dim);font-size:.9rem;overflow-wrap:anywhere}footer::before{content:\"\";display:block;border-top:1px solid var(--line);margin-bottom:14px}textarea{resize:vertical}.crumb{margin:0 0 4px;color:var(--dim);font-size:.9rem}.head{margin-bottom:14px;align-items:center}.tabs{display:flex;flex-wrap:wrap;gap:0 4px;border-bottom:1px solid var(--line);margin:0 0 16px}.tabs a{padding:8px 12px;text-decoration:none;color:var(--ink);border-bottom:3px solid transparent;margin-bottom:-1px}.tabs a:hover{background:var(--card)}.tabs a[aria-current]{border-color:var(--main);color:var(--main);font-weight:600}.note{background:var(--card);border:1px solid var(--main);border-left-width:5px;border-radius:8px;padding:6px 14px;margin:0 0 16px}.pass{font:600 1.25rem ui-monospace,monospace;letter-spacing:.06em;user-select:all;overflow-wrap:anywhere}" +
        ".card{display:block;background:var(--card);border:1px solid var(--line);border-radius:10px;padding:16px;margin:0 0 16px;min-width:0}.w0>.slim{max-width:420px}.card>:last-child{margin-bottom:0}.cards{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,340px),1fr));gap:16px;margin-bottom:16px}.cards .card{margin:0}form.card h2:not(:first-of-type){margin-top:1.4em}.top{display:flex;justify-content:space-between;gap:12px;align-items:baseline}.top h2{margin:0}.seats{white-space:nowrap;font-weight:600;color:var(--dim)}.tags{display:flex;flex-wrap:wrap;gap:6px}.tag{background:var(--in);border:1px solid var(--line);border-radius:99px;padding:1px 10px;font-size:.9rem;overflow-wrap:anywhere}.tag.on{background:var(--main);border-color:var(--main);color:var(--on);font-weight:600}.links{display:flex;flex-wrap:wrap;gap:4px 20px}.code{letter-spacing:.12em;font-family:ui-monospace,monospace;font-size:1.1em}dl{display:grid;grid-template-columns:auto 1fr;gap:6px 16px;margin:.6em 0}dt{color:var(--dim)}dd{margin:0}" +
        "label{display:block;margin:0 0 12px}input,select,textarea{display:block;box-sizing:border-box;width:100%;font:inherit;padding:8px;margin-top:4px;border:1px solid var(--line);border-radius:6px;background:var(--in);color:var(--ink)}.check{padding-left:28px;position:relative}.check input{position:absolute;left:0;top:4px;width:18px;height:18px;margin:0}button,.btn{display:inline-block;font:inherit;font-weight:600;padding:8px 16px;border:1px solid transparent;border-radius:6px;background:var(--main);color:var(--on);text-decoration:none;cursor:pointer;margin-right:8px}button.quiet{background:none;border-color:var(--line);color:var(--ink);font-weight:400;margin:0;padding:6px 12px}fieldset{border:1px solid var(--line);border-radius:8px;margin:0 0 12px;padding:12px 12px 0;min-width:0}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));gap:0 16px;align-items:end}" +
        ".wide{overflow-x:auto}table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:6px 8px;border-top:1px solid var(--line);font-variant-numeric:tabular-nums}tr:first-child th{border:0}th{color:var(--dim);font-weight:600}.top3 td{font-weight:600}.who,.games,.book{list-style:none;margin:.5em 0;padding:0}.who li{display:flex;flex-wrap:wrap;gap:8px 16px;align-items:center;justify-content:space-between;padding:8px 0;border-top:1px solid var(--line)}.who li:first-child{border:0}.who li>div{flex:1;min-width:200px;overflow-wrap:anywhere}.act{display:flex;gap:8px;align-items:center;margin:0}.act label{margin:0}.act select{margin:0;width:230px;min-width:0;max-width:60vw}.games li{display:grid;grid-template-columns:1fr auto 1fr;gap:12px;padding:5px 0}.games li span:first-child{text-align:right}.games span{overflow-wrap:anywhere}.games b{color:var(--main);font-variant-numeric:tabular-nums}.book li{display:grid;grid-template-columns:3.2em minmax(5em,9em) 1fr;gap:12px;padding:6px 0;border-top:1px solid var(--line)}.book time{color:var(--dim)}.book span,.book b{overflow-wrap:anywhere}.res li{display:grid;grid-template-columns:1fr auto 1fr;gap:2px 12px;padding:8px 0;border-top:1px solid var(--line)}.res li>span{overflow-wrap:anywhere}.res li>span:first-child{text-align:right}.res small{grid-column:1/-1;text-align:center;color:var(--dim)}.res form{grid-column:1/-1;justify-content:center}.res{list-style:none;margin:.5em 0;padding:0}.pages{display:flex;justify-content:space-between;gap:12px}@media(max-width:560px){.book li{grid-template-columns:3.2em 1fr}.book span{grid-column:1/-1}}" +
        ".win{font-size:1.2rem;border:1px solid var(--main);border-radius:8px;padding:10px 14px;margin:0 0 12px}.cup{display:grid;column-gap:32px;grid-auto-rows:1fr;padding-bottom:4px}.cup h3{margin:0 0 4px;font-size:.95rem;color:var(--dim)}.cup h3.on{color:var(--main)}.cell{position:relative;display:flex;align-items:center;padding:5px 0;min-width:0}.match{width:100%;border:1px solid var(--line);border-radius:8px;background:var(--in);overflow:hidden}.match.live{border-color:var(--main)}.cell.dn::after,.cell.up::after,.cell.in::before{content:'';position:absolute;width:16px;border:0 solid var(--join)}.cell.dn::after{left:100%;top:calc(50% - 1px);bottom:0;border-width:2px 2px 0 0}.cell.up::after{left:100%;top:0;bottom:calc(50% - 1px);border-width:0 2px 2px 0}.cell.in::before{right:100%;top:calc(50% - 1px);border-top-width:2px}" +
        ".side{display:flex;gap:8px;align-items:baseline;padding:4px 10px;min-height:33px}.side+.side{border-top:1px solid var(--line)}.side span{flex:1;min-width:0;overflow-wrap:anywhere}.side b{min-width:1.4em;text-align:right;font-variant-numeric:tabular-nums}.side small{color:var(--dim);white-space:nowrap}.side.won{font-weight:700;box-shadow:inset 4px 0 var(--main)}.side.lost{color:var(--dim)}.side.lost b{font-weight:400}.st{font-size:.82rem;line-height:1.35;color:var(--dim);padding:3px 10px 5px;border-top:1px solid var(--line)}.st.on{color:var(--main);font-weight:600}.st.on::before{content:'';display:inline-block;width:8px;height:8px;border-radius:50%;background:var(--main);margin-right:7px}";
}
