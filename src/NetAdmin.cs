// What the server does with players: throwing out, bans, the check for changed games, live goals, and the page for all that
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

static partial class NetServer
{
    // ---- bans, for one lobby or (lobby -1) the whole server. Somebody thrown out stays outside for a minute, that is a ban with an end
    class Ban { public int id, lobby, pid; public string key = "", hw = "", ip = "", name = ""; public DateTime at, until = DateTime.MaxValue; }
    static readonly List<Ban> bans = new List<Ban>(); static int banIds;   // under lk
    static string Barred(int lobby, int pid, string key, string hw, IPAddress ip)
    {
        lock (lk) { var now = DateTime.UtcNow; bans.RemoveAll(b => b.until < now); string a = ip.ToString(); var hit = bans.Where(b => (b.lobby < 0 || b.lobby == lobby) && (pid != 0 && b.pid == pid || key != "" && b.key == key || hw != "" && b.hw == hw || b.ip != "" && b.ip == a)).OrderBy(b => b.lobby).FirstOrDefault(); return hit == null ? null : hit.lobby < 0 ? "125" : "124"; }
    }
    // the console as such, so that a new Mii does not help. Only a check sum of it is kept
    static string Hardware(Dictionary<string, string> p)
    {
        string m = p.ContainsKey("macadr") ? p["macadr"] : "", c = p.ContainsKey("csnum") ? p["csnum"] : ""; if (m.Length != 12 || m.Trim('0') == "") return ""; using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes("strikers " + m + " " + c)), 0, 10).Replace("-", "");
    }
    static void Throw(Player p)   // the connection ends, and with it a match that is running
    {
        foreach (var x in AllPipes()) if (x.pid == p.pid) { x.who = null; x.other.who = null; } if (p.old != null) try { p.old.Close(); } catch (Exception) { }
    }
    static void Kick(Player p, int lobby, bool ban, bool withIp)   // under lk
    {
        if (ban) bans.RemoveAll(b => b.pid == p.pid && b.lobby == lobby); bans.Add(new Ban { id = ++banIds, lobby = lobby, pid = p.pid, key = p.key, hw = ban ? p.hw : "", ip = ban && withIp ? p.addr : "", name = p.name, at = DateTime.UtcNow, until = ban ? DateTime.MaxValue : DateTime.UtcNow.AddMinutes(1) });
        Say(p.name + (!ban ? " rausgeworfen" : lobby < 0 ? " vom Server gebannt" : " aus der Lobby gebannt")); if (ban) foreach (var l in lobbies.Values.Where(x => x.cup != null && x.cup.phase == 1 && (lobby < 0 || x.id == lobby))) { int s = l.cup.Seat(p.pid); if (s >= 0) { l.cup.gone.Add(s); CupGone(l); } } dirty = true; Throw(p);
    }

    // ---- check for changed games. The mod adds up the program of the game in memory and looks for the tools that run cheat codes. "Good" is
    // that sum for the version this server belongs to (tools\Get-Sum.ps1). A program of the player's own making could tell anything here
    static int guard = 2; const int ModV = 35; /* oldest one, as the mod sends it: 35 is 1.0.0 and it only ever grows. For people: */ const string ModName = "1.0.0";   // 0 off, 1 only note it, 2 do not let them in. Cheat codes never get in
    static readonly HashSet<uint> allowed = new HashSet<uint>();
    class Note { public DateTime at; public int pid; public string name = "", text = ""; public uint sum; }
    static readonly List<Note> notes = new List<Note>();
    const int FHome = 1, FSync = 2, FCodes = 4, FRun = 8;
    static string Odd(string text) { int i = 0; object m = null; if (text.StartsWith("(")) try { m = Unpack(text, ref i); } catch (Exception) { } return m is Msg ? Read((Msg)m) : text; }   // before v32 the plain text
    static string NameOfPid(int pid) { lock (known) { var p = ByPid(pid); return p != null && p.name != "Spieler" ? p.name : "Mii " + pid; } }
    static void Remark(int pid, string name, Msg what, uint sum)
    {
        string text = Pack(what); lock (notes) { if (notes.Any(n => n.pid == pid && n.text == text && (DateTime.UtcNow - n.at).TotalMinutes < 60)) return; notes.Add(new Note { at = DateTime.UtcNow, pid = pid, name = name, text = text, sum = sum }); if (notes.Count > 100) notes.RemoveAt(0); } dirty = true; Say("auffaellig: " + name + ", " + Read(what));
    }
    static Msg Wrong(int flags, uint sum) { bool ok; lock (allowed) ok = sum == Good || allowed.Contains(sum); return (flags & FCodes) != 0 ? Mk("Cheat-Codes sind aktiv") : !ok ? Mk("das Programm des Spiels ist verändert") : null; }
    // what each question of the mod says besides: version at 16, flags at 17, sum at 20
    static bool Clean(byte[] d, int pid, string name)
    {
        if (d.Length >= 24 && (d[17] & FCodes) != 0) { Remark(pid, name, Wrong(FCodes, 0), 0); return false; } if (guard == 0) return true; if (d.Length < 24 || d[16] < ModV) return guard < 2; Msg w = Wrong(d[17], (uint)Be(d, 20)); if (w == null) return true; Remark(pid, name, w, (d[17] & FCodes) != 0 ? 0 : (uint)Be(d, 20)); return guard < 2;
    }

    // ---- live goals: during a match each mod sends, among the messages to the other one that come through here, E7 "SGL", player, goals at
    // home, goals away, flags, 0, sum
    class Live { public int pid, own, other, foe; public DateTime at; public bool sync; public HashSet<int> used = new HashSet<int>(); /* rankings this match has counted for */ }
    static readonly Dictionary<int, Live> live = new Dictionary<int, Live>();
    static void Report(Pipe p, byte[] d)
    {
        int i = Array.IndexOf(d, (byte)0xe7); while (i >= 0 && i + 16 <= d.Length && !(d[i + 1] == 'S' && d[i + 2] == 'G' && d[i + 3] == 'L')) i = Array.IndexOf(d, (byte)0xe7, i + 1); if (i < 0 || i + 16 > d.Length) return;
        int pid = Be(d, i + 4), f = d[i + 10]; Player me; lock (online) if (!online.TryGetValue(pid, out me) || me.ip != Num4(p.who)) return; p.pid = pid; Player he = null; lock (online) online.TryGetValue(p.other.pid, out he);
        lock (live) { Live v; if (!live.TryGetValue(pid, out v)) live[pid] = v = new Live { pid = pid }; bool home = (f & FHome) != 0; v.own = d[i + (home ? 8 : 9)]; v.other = d[i + (home ? 9 : 8)]; v.foe = he == null ? 0 : he.pid; v.at = DateTime.UtcNow; if ((f & FRun) != 0) v.used.Clear(); if ((f & FSync) != 0 && !v.sync) { v.sync = true; Remark(pid, me.name, Mk("die beiden Spiele liefen auseinander, Gegner {0}. Das passiert, wenn auf einer Seite Werte verändert sind, selten auch durch eine Störung", he == null ? "?" : he.name), 0); } if ((f & FSync) == 0) v.sync = false; }
        if (guard > 0 || (f & FCodes) != 0) { uint sum = (uint)Be(d, i + 12); Msg w = sum == 0 && (f & FCodes) == 0 ? null : Wrong(f, sum); if (w != null) { Remark(pid, me.name, w, (f & FCodes) != 0 ? 0 : sum); if (guard == 2 || (f & FCodes) != 0) { p.who = null; p.other.who = null; if (me.old != null) try { me.old.Close(); } catch (Exception) { } } } }
        if (he != null) CupLive(me.lobby, pid, he.pid);
    }
    static int Num4(IPAddress a) { return a == null ? 0 : IPAddress.NetworkToHostOrder(BitConverter.ToInt32(a.GetAddressBytes(), 0)); }
    // goals of these two as either of them has told in the last seconds: null = not playing
    static int[] Goals(int a, int b, int seconds)
    {
        lock (live) { Live v; var now = DateTime.UtcNow; if (live.TryGetValue(a, out v) && v.foe == b && (now - v.at).TotalSeconds < seconds) return new[] { v.own, v.other }; if (live.TryGetValue(b, out v) && v.foe == a && (now - v.at).TotalSeconds < seconds) return new[] { v.other, v.own }; return null; }
    }
    static List<int[]> Playing(int lobby) { var r = new List<int[]>(); lock (online) lock (live) foreach (var v in live.Values.Where(x => (DateTime.UtcNow - x.at).TotalSeconds < 20)) { Player p; if (online.TryGetValue(v.pid, out p) && p.lobby == lobby && v.foe != 0 && !r.Any(y => y[0] == v.foe)) r.Add(new[] { v.pid, v.foe, v.own, v.other }); } return r; }
    static string NameNow(int pid) { Player p; lock (online) return online.TryGetValue(pid, out p) ? p.name : "?"; }
    // a victory only counts for somebody who has just played, and not against what the opponent's game says. null = all right
    static string Doubt(int pid, int cat)
    {
        if (guard < 2) return null; lock (live) { Live v, w; if (!live.TryGetValue(pid, out v) || (DateTime.UtcNow - v.at).TotalMinutes > 10) return "ein Sieg ohne Match"; if (!v.used.Add(cat)) return "ein zweiter Sieg für dasselbe Match"; if (v.own < v.other) return "ein Sieg, obwohl der Spielstand dagegen spricht"; if (live.TryGetValue(v.foe, out w) && w.foe == pid && Math.Abs((w.at - v.at).TotalSeconds) < 30 && w.own > w.other) return "beide Spiele melden einen anderen Sieger"; return null; }
    }

    // ---- file: "B" bans, "N" remarks, "G" what the check does and the sums that are allowed
    static void KeepAdmin(List<string> o)
    {
        lock (lk) foreach (var b in bans.Where(x => x.until == DateTime.MaxValue)) o.Add(string.Join("\t", "B", b.lobby.ToString(), b.pid.ToString(), B64(b.key), b.hw, b.ip, B64(b.name), b.at.Ticks.ToString()));
        lock (notes) foreach (var n in notes) o.Add(string.Join("\t", "N", n.at.Ticks.ToString(), n.pid.ToString(), B64(n.name), B64(n.text), n.sum.ToString())); lock (allowed) o.Add("G\t" + guard + "\t" + string.Join(" ", allowed));
    }
    static string Alike(string ip) { IPAddress a; return IPAddress.TryParse(ip, out a) ? Known(a).ToString() : ""; }   // up to v36 with the real address
    static void LoadAdmin(string[] a)
    {
        if (a[0] == "B" && a.Length == 8) bans.Add(new Ban { id = ++banIds, lobby = int.Parse(a[1]), pid = int.Parse(a[2]), key = UnB64(a[3]), hw = a[4], ip = Alike(a[5]), name = UnB64(a[6]), at = new DateTime(long.Parse(a[7]), DateTimeKind.Utc) });
        else if (a[0] == "N" && a.Length == 6) notes.Add(new Note { at = new DateTime(long.Parse(a[1]), DateTimeKind.Utc), pid = int.Parse(a[2]), name = UnB64(a[3]), text = UnB64(a[4]), sum = uint.Parse(a[5]) });
        else if (a[0] == "G" && a.Length == 3) { guard = int.Parse(a[1]); foreach (string x in a[2].Split(' ')) if (x != "") allowed.Add(uint.Parse(x)); }
    }

    // ---- page: who is here, with what can be done, who is banned, what looked odd
    static string Hid(Session me, int back) { return "<input type=hidden name=form value='" + me.form + "'><input type=hidden name=zu value='" + (back == -2 ? "schutz" : back.ToString()) + "'>"; }
    static string Players(Session me, int lobby)   // lobby -1 = all
    {
        Player[] all; lock (online) all = online.Values.Where(p => lobby < 0 || p.lobby == lobby).OrderBy(p => p.lobby).ThenBy(p => p.since).ToArray(); if (all.Length == 0) return "<p class=dim>" + T("Gerade ist niemand da.") + "</p>"; var b = new StringBuilder("<ul class=who>");
        foreach (var p in all)
        {
            string where = ""; Lobby l; lock (lk) if (lobby < 0) where = lobbies.TryGetValue(p.lobby, out l) ? Title(l) : T("keine Lobby"); int n = (int)(DateTime.UtcNow - p.since).TotalMinutes; bool inside = p.lobby >= 0;
            b.Append("<li><div><b>" + H(p.name) + "</b> <span class=dim>" + H(where) + (where == "" ? "" : ", ") + T("seit {0} Min.", n) + "</span></div><form method=post action='/spieler' class=act>" + Hid(me, lobby) + "<input type=hidden name=pid value='" + p.pid + "'><select name=was aria-label='" + H(T("Aktion")) + "'><option value=''>" + T("Aktion") + " …<option value=raus>" + T("Rauswerfen") + (inside ? "<option value=lobby>" + T("Aus dieser Lobby bannen") + "<option value=lobbyip>" + T("Aus dieser Lobby bannen, samt IP-Adresse") : "") + "<option value=server>" + T("Vom ganzen Server bannen") + "<option value=serverip>" + T("Vom ganzen Server bannen, samt IP-Adresse") + "</select><button class=quiet>OK</button></form></li>");
        }
        return b + "</ul>";
    }
    static string Banned(Session me, int lobby)
    {
        var b = new StringBuilder(); lock (lk) foreach (var x in bans.Where(y => y.until == DateTime.MaxValue && (lobby < 0 || y.lobby == lobby)).OrderByDescending(y => y.at)) { Lobby l; string where = x.lobby < 0 ? T("ganzer Server") : lobbies.TryGetValue(x.lobby, out l) ? Title(l) : T("gelöschte Lobby"); b.Append("<li><div><b>" + H(x.name) + "</b> <span class=dim>" + H(where) + (x.ip != "" ? ", " + T("samt IP-Adresse") : "") + ", " + T("seit {0}", Day(x.at.ToLocalTime())) + "</span></div><form method=post action='/spieler' class=act>" + Hid(me, lobby) + "<input type=hidden name=was value=frei><input type=hidden name=id value='" + x.id + "'><button class=quiet>" + T("Aufheben") + "</button></form></li>"); }
        return b.Length == 0 ? "<p class=dim>" + T("Niemand ist gebannt.") + "</p>" : "<ul class=who>" + b + "</ul>";
    }
    static string AdminPage(Session me)
    {
        return "<section class=card><h2>" + T("Gerade da") + "</h2>" + Players(me, -1) + "<p class=dim>" + T("Wer rausgeworfen wird, kann nach einer Minute wiederkommen.") + " " + T("Ein Bann gilt für den Spieler und seine Konsole, bis er aufgehoben wird. Eine IP-Adresse teilen sich oft mehrere Leute in einem Haushalt.") + "</p></section><section class=card><h2>" + T("Gebannt") + "</h2>" + Banned(me, -1) + "</section>";
    }
    static readonly string[] Levels = { "Aus", "Nur melden: Auffälliges steht unten, alle dürfen spielen", "Streng: Auch veränderte Spiele und Mod-Versionen vor 1.0.0 werden abgewiesen, Siege ohne echtes Match zählen nicht" };
    static string GuardPage(Session me)   // moderators may look, only the admin changes it
    {
        var b = new StringBuilder("<section class=card><h2>" + T("Was der Server zulässt") + "</h2><p>" + T("Cheat-Codes sind online immer gesperrt, egal was hier gewählt ist. Offline funktionieren sie mit dem Mod.") + "</p>"); if (!me.Master) b.Append("<p><b>" + T(Levels[guard]) + "</b></p><p class=dim>" + T("Ändern kann das nur der Admin.") + "</p>"); else { b.Append("<form method=post action='/spieler'>" + Hid(me, -2) + "<input type=hidden name=was value=schutz>"); for (int i = 2; i >= 0; i--) b.Append("<label class=check><input type=radio name=stufe value=" + i + (guard == i ? " checked" : "") + "> " + T(Levels[i]) + "</label>"); b.Append("<button>" + T("Speichern") + "</button></form>"); }
        b.Append("<p class=dim>" + T("Geprüft wird beim Anmelden, in den Menüs und während der Matches. Wer den Mod selbst umbaut, kann diese Prüfung täuschen. Dagegen vergleicht das Spiel laufend beide Seiten und bricht das Match ab, wenn sie auseinanderlaufen.") + "</p></section><section class=card><h2>" + T("Aufgefallen") + "</h2>");
        var shown = new HashSet<int>(); Note[] n; lock (notes) n = notes.OrderByDescending(x => x.at).Take(30).ToArray(); if (n.Length == 0) b.Append("<p class=dim>" + T("Bisher nichts.") + "</p>"); else { b.Append("<ul class=who>"); foreach (var x in n) { bool may; lock (allowed) may = me.Master && x.sum != 0 && !allowed.Contains(x.sum) && x.sum != Good; Player k; k = ByPid(x.pid); if (k != null && k.other == "") k = null; if (k != null && shown.Add(x.pid)) b.Append("<li><div><b>" + H(x.name) + "</b>: " + T("Benutzt dieser Spieler jetzt eine andere Konsole oder einen anderen PC?") + "</div><form method=post action='/spieler' class=act>" + Hid(me, -2) + "<input type=hidden name=was value=konsole><input type=hidden name=pid value='" + x.pid + "'><button class=quiet>" + T("Neue Konsole erlauben") + "</button></form></li>");
            b.Append("<li><div>" + Day(x.at.ToLocalTime(), true) + " <b>" + H(x.name) + "</b>: " + H(Odd(x.text)) + "</div>" + (may ? "<form method=post action='/spieler' class=act>" + Hid(me, -2) + "<input type=hidden name=was value=erlauben><input type=hidden name=summe value='" + x.sum + "'><button class=quiet>" + T("Dieses Spiel erlauben") + "</button></form>" : "") + "</li>"); } b.Append("</ul>"); if (me.Master) b.Append("<form method=post action='/spieler'>" + Hid(me, -2) + "<input type=hidden name=was value=leeren><button class=quiet>" + T("Liste leeren") + "</button></form>"); }
        return b + "</section>";
    }
    static void AdminPost(Func<string, string> v, Session me)
    {
        int n; Player p = null; string was = v("was"); if (int.TryParse(v("pid"), out n)) lock (online) online.TryGetValue(n, out p); Func<int, Msg> where = z => { Lobby l; return z < 0 ? Mk("ganzer Server") : lobbies.TryGetValue(z, out l) ? Mk("Lobby „{0}“", Named(l)) : Mk("gelöschte Lobby"); };
        if (was == "frei") { lock (lk) if (int.TryParse(v("id"), out n)) { var b = bans.FirstOrDefault(x => x.id == n); if (b != null) { bans.Remove(b); Act(me, "Bann von {0} aufgehoben ({1})", b.name, where(b.lobby)); me.flash = "<p>" + T("{0} darf wieder mitspielen.", H(b.name)) + "</p>"; } } dirty = true; }
        else if (was == "konsole") { Player k; lock (known) { k = known.Values.FirstOrDefault(x => x.pid == n && x.other != ""); if (k != null) { k.bound = k.other == "?" ? "" : k.other; k.other = ""; } } if (k != null) { dirty = true; Act(me, "Neue Konsole für {0} erlaubt (Spieler {1})", NameOfPid(n), n); me.flash = "<p>" + T("{0} kann sich jetzt mit der neuen Konsole anmelden.", H(NameOfPid(n))) + "</p>"; } }
        else if (was == "schutz" || was == "erlauben" || was == "leeren")
        {
            if (!me.Master) return; dirty = true; if (was == "schutz") { if (int.TryParse(v("stufe"), out n) && n >= 0 && n <= 2 && n != guard) { guard = n; Act(me, "Cheat-Schutz geändert. {0}", Mk(Levels[n])); } me.flash = "<p>" + T("Gespeichert.") + "</p>"; }
            else if (was == "erlauben") { uint s; if (uint.TryParse(v("summe"), out s) && s != 0) { lock (allowed) if (allowed.Count < 100) allowed.Add(s); Act(me, "Verändertes Spiel erlaubt, Prüfsumme {0}", s.ToString("X8")); } } else { lock (notes) notes.Clear(); Act(me, "Liste „Aufgefallen“ geleert"); }
        }
        else if (p != null) lock (lk) { bool ip = was.EndsWith("ip"); int to = p.lobby; if (was == "raus") Kick(p, to < 0 ? to = int.MaxValue : to, false, false); else if (was.StartsWith("lobby") && to >= 0) Kick(p, to, true, ip); else if (was.StartsWith("server")) Kick(p, to = -1, true, ip); else return; string m = was == "raus" ? "{0} rausgeworfen ({1}, Spieler {2})" : ip ? "{0} gebannt, samt IP-Adresse ({1}, Spieler {2})" : "{0} gebannt ({1}, Spieler {2})"; Act(me, m, p.name, where(to), p.pid); me.flash = "<p>" + H(T(m, p.name, Read(where(to)), p.pid)) + "</p>"; } else if (v("pid") != "") me.flash = "<p class=bad>" + T("Dieser Spieler ist gerade nicht mehr angemeldet.") + "</p>";
    }
}
