// Tournament of a lobby: 4 to 64 players, who loses is out. The bracket lies in "slot": first the seats of the first round, behind them
// the winners of match 0, 1, 2 ... So match m is played by slot 2m and 2m+1, its winner stands in slot size+m, the last slot is the champion
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

static partial class NetServer
{
    class CupMatch { public bool live, done, begun; /* begun: they have really played since Go */ public int tok, winner = -1, quit, ga = -1, gb = -1; /* quit: who lost the connection; goals as told last */ public Msg why; public DateTime at, since = DateTime.UtcNow, halt, broke, quitAt; public Dictionary<int, int> got = new Dictionary<int, int>(); public Dictionary<int, int> wins = new Dictionary<int, int>(); public HashSet<int> ready = new HashSet<int>(); }
    class Cup   // all access under lk
    {
        public int size, phase, tok = 1;   // phase: 0 waits for players, 1 running, 2 over
        public int[] pid; public string[] name; public int[] slot; public CupMatch[] m = new CupMatch[0]; public HashSet<int> ready = new HashSet<int>(), gone = new HashSet<int>(); /* gone: seats of players who were banned */
        public Cup(int n) { size = n; pid = new int[n]; name = new string[n]; slot = Enumerable.Repeat(-1, 2 * n - 1).ToArray(); }
        public int Seat(int p) { return phase == 0 ? -1 : Array.IndexOf(pid, p); }
        public int A(int k) { return slot[2 * k]; }
        public int B(int k) { return slot[2 * k + 1]; }
        public int Next(int seat) { for (int k = 0; k < m.Length; k++) if (!m[k].done && (A(k) == seat || B(k) == seat)) return k; return -1; }
        public bool Open(int k) { return !m[k].done && A(k) >= 0 && B(k) >= 0; }
        public bool Bye(int k) { return k < size / 2 && m[k].done && B(k) < 0; }   // nobody to play against in the first round
        public string Best { get { int s = slot[2 * size - 2]; return s < 0 ? "?" : name[s]; } }
        public int NewTok() { tok = tok % 250 + 1; return tok; }
    }
    static Cup CupOf(int lobby) { Lobby l; return lobbies.TryGetValue(lobby, out l) ? l.cup : null; }
    static List<Player> Here(int lobby) { lock (online) return online.Values.Where(x => x.lobby == lobby).OrderBy(x => x.since).ThenBy(x => x.pid).ToList(); }
    static bool IsHere(int lobby, int pid) { Player p; lock (online) return online.TryGetValue(pid, out p) && p.lobby == lobby; }
    static void Go(Lobby l, int k) { var c = l.cup; var x = c.m[k]; x.live = true; x.begun = false; x.quit = 0; x.broke = default(DateTime); x.ga = x.gb = -1; x.tok = c.NewTok(); x.at = DateTime.UtcNow; x.wins.Clear(); x.got.Clear(); x.ready.Clear(); Say("Turnier " + l.name + ": " + c.name[c.A(k)] + " gegen " + c.name[c.B(k)]); }
    static void Halt(Cup c, int k) { var x = c.m[k]; if (x.live && x.begun) x.broke = x.since = DateTime.UtcNow; x.live = false; x.halt = DateTime.UtcNow; x.tok = c.NewTok(); x.ready.Clear(); }
    static void Draw(Lobby l, List<Player> all)
    {
        // with fewer players the bracket gets as small as it can be. Then each match of the first round has at least one player; who has nobody
        // to play against is in the second round at once
        int n = all.Count, size = Sizes.First(x => x >= n), half = size / 2; var c = l.cup = new Cup(size) { tok = l.cup.tok, phase = 1 }; lock (rnd) all = all.OrderBy(x => rnd.Next()).ToList(); int[] full; lock (rnd) full = Enumerable.Range(0, half).OrderBy(x => rnd.Next()).Take(n - half).ToArray();
        for (int i = 0; i < size; i++) c.name[i] = ""; for (int i = 0; i < n; i++) { int s = i < half ? 2 * i : 2 * full[i - half] + 1; c.pid[s] = all[i].pid; c.name[s] = all[i].name; c.slot[s] = s; }
        c.m = Enumerable.Range(0, size - 1).Select(i => new CupMatch { tok = c.NewTok() }).ToArray(); Say("Turnier " + l.name + ": ausgelost, " + n + " Spieler"); for (int k = 0; k < half; k++) if (c.B(k) >= 0) Go(l, k); else { c.m[k].done = true; c.m[k].winner = 2 * k; c.slot[size + k] = 2 * k; } dirty = true;
    }
    const int MinPart = 3;
    static bool Enough(Lobby l, int here) { return here >= (l.part ? MinPart : l.cup.size); }
    static readonly int[] Sizes = { 4, 8, 16, 32, 64 };
    // somebody is banned: the opponent goes on, now or as soon as there is one
    static void CupGone(Lobby l) { var c = l.cup; for (bool again = c.gone.Count > 0; again && c.phase == 1;) { again = false; for (int k = 0; k < c.m.Length; k++) if (c.Open(k) && (c.gone.Contains(c.A(k)) || c.gone.Contains(c.B(k)))) { Win(l, k, c.gone.Contains(c.A(k)) ? c.B(k) : c.A(k)); again = true; break; } } }
    static void CupLive(int lobby, int pid, int foe)
    {
        lock (lk) { var c = CupOf(lobby); if (c == null || c.phase != 1) return; int s = c.Seat(pid), k = s < 0 ? -1 : c.Next(s); if (k < 0 || !c.Open(k) || !c.m[k].live || c.Next(c.Seat(foe)) != k) return; var x = c.m[k]; x.begun = true; var g = Goals(c.pid[c.A(k)], c.pid[c.B(k)], 20); if (g != null) { x.ga = g[0]; x.gb = g[1]; } }
    }
    static void CupQuit(Player p) { var c = CupOf(p.lobby); if (c == null || c.phase != 1) return; int s = c.Seat(p.pid), k = s < 0 ? -1 : c.Next(s); if (k >= 0 && c.m[k].live && c.m[k].begun && c.m[k].quit == 0) { c.m[k].quit = p.pid; c.m[k].quitAt = DateTime.UtcNow; } }
    // 0 not here, 1 logged in, 2 on the page of the tournament, 3 ready
    static int There(Lobby l, CupMatch x, int pid) { Player p; lock (online) if (!online.TryGetValue(pid, out p) || p.lobby != l.id) return 0; return (DateTime.UtcNow - p.seen).TotalSeconds > 12 ? 1 : x.ready.Contains(pid) ? 3 : 2; }
    // every 3 s: matches that broke off, and players who do not come, by the rules of the lobby
    static void CupWatch()
    {
        lock (lk) foreach (var l in lobbies.Values.Where(x => x.cup != null && x.cup.phase == 1).ToArray())
            {
                CupGone(l); var c = l.cup; var now = DateTime.UtcNow; for (int k = 0; k < c.m.Length; k++)
                {
                    if (!c.Open(k)) continue; var x = c.m[k]; int a = There(l, x, c.pid[c.A(k)]), b = There(l, x, c.pid[c.B(k)]); int w = -1; Msg why = null;
                    if (x.live && (x.quit != 0 && (now - x.quitAt).TotalSeconds > 10 || a == 0 && b == 0 && (now - x.at).TotalSeconds > 60)) { Say("Turnier " + l.name + ": Match " + c.name[c.A(k)] + " gegen " + c.name[c.B(k)] + " abgebrochen"); Halt(c, k); }
                    if (!x.live && x.broke != default(DateTime))
                    {
                        if (l.lost == 0) x.broke = default(DateTime);
                        else if (l.lost == 2) { int d = Won(x, c.pid[c.A(k)]) - Won(x, c.pid[c.B(k)]); if (d == 0 && x.ga >= 0) d = x.ga - x.gb; if (d != 0) { w = d > 0 ? 0 : 1; why = Mk("führte beim Abbruch"); } x.broke = default(DateTime); }
                        else if (x.quit != 0) { if (a + b > 0) { w = c.pid[c.A(k)] == x.quit ? 1 : 0; why = Mk("Gegner hat das Match verlassen"); x.broke = default(DateTime); } }
                        else if ((now - x.broke).TotalSeconds > 45) { if ((a < 2) != (b < 2)) { w = a < 2 ? 1 : 0; why = Mk("Gegner ist nach dem Abbruch nicht zurückgekommen"); } if (a + b > 0) x.broke = default(DateTime); }
                    }
                    if (w < 0 && l.wait > 0 && !x.live && (now - x.since).TotalMinutes >= l.wait && (now - x.halt).TotalSeconds > 25 && Here(l.id).Count > 0) { why = Mk("Gegner war nach {0} Min. nicht bereit", l.wait); if (a != b) w = a > b ? 0 : 1; else { lock (rnd) w = rnd.Next(2); why = Mk("beide nicht bereit, das Los hat entschieden"); } }
                    if (w >= 0) { x.why = why; Win(l, k, w == 0 ? c.A(k) : c.B(k)); Say("Turnier " + l.name + ": " + Read(why)); CupGone(l); }
                }
            }
    }
    static int Left(Lobby l, CupMatch x) { return l.wait <= 0 || x.live || x.done ? 0 : (int)Math.Max(1, Math.Ceiling(l.wait - (DateTime.UtcNow - x.since).TotalMinutes)); }   // minutes until the server decides, 0 = never
    static void Win(Lobby l, int k, int seat)
    {
        var c = l.cup; var x = c.m[k]; x.done = true; x.live = false; x.winner = seat; x.ready.Clear(); c.slot[c.size + k] = seat; dirty = true; if (k < c.m.Length - 1) c.m[c.size / 2 + k / 2].since = DateTime.UtcNow; Say("Turnier " + l.name + ": " + c.name[seat] + " gewinnt");
        if (k == c.m.Length - 1) { c.phase = 2; Say("Turnier " + l.name + ": Sieger ist " + c.name[seat]); CupOver(l); }
    }
    // the sums a game sends for the ranking: at the start of a match one defeat more, at the end one victory more if it was won.
    // In a series each match counts; "need" victories decide it, 0 = this one does not count
    static void CupResult(int lobby, int pid, int wins, int need)
    {
        lock (lk)
        {
            var c = CupOf(lobby); if (c == null || c.phase != 1) return; int s = c.Seat(pid), k = s < 0 ? -1 : c.Next(s); if (k < 0 || !c.Open(k)) return; var x = c.m[k]; int was;
            if (!x.wins.TryGetValue(pid, out was)) { if (x.live) x.wins[pid] = wins; return; } if (need == 0) { x.wins[pid] += wins - was - Won(x, pid); return; } x.begun = true; x.got[pid] = wins - was; if (wins - was >= need) { Win(lobbies[lobby], k, s); CupGone(lobbies[lobby]); }
        }
    }
    static int Won(CupMatch x, int pid) { int n; return x.got.TryGetValue(pid, out n) ? n : 0; }
    // a player has come back without a result, or has logged in again: the match is to be played again
    static void CupLogin(int lobby, int pid, bool cut) { lock (lk) { var c = CupOf(lobby); if (c == null || c.phase != 1) return; int s = c.Seat(pid), k = s < 0 ? -1 : c.Next(s); if (k >= 0 && c.m[k].live) { if (cut && c.m[k].begun && c.m[k].quit == 0) c.m[k].quit = pid; Halt(c, k); } } }
    static bool CupPair(int lobby, int a, int b)   // may these two find each other?
    {
        lock (lk) { var c = CupOf(lobby); if (c == null) return true; if (c.phase != 1) return false; int s = c.Seat(a), t = c.Seat(b); if (s < 0 || t < 0) return false; int k = c.Next(s); return k >= 0 && k == c.Next(t) && c.m[k].live; }
    }
    static bool CupMayJoin(Lobby l, int pid) { return l.cup.phase == 0 ? Count(l.id, pid) < l.max : l.cup.Seat(pid) >= 0; }

    // the game asks every 1.5 s: "SLB3", player, number it is ready for, 1 = waits on the page, number of the last match it has started, 0,
    // clock, version and check (NetAdmin.cs) -> FE FD "L3", clock, phase, size, players here, own seat, what to do, number for that, own
    // match, minutes until the server decides (0 = never), 15 slots, 0, and for each of the 8 seats a name (10 letters), its goals + 1 while
    // it plays, and a byte: 1 here, 2 ready, 4 plays. Seats and slots 255 = nobody. The page has room for 8: of a larger tournament it gets
    // the eight around the player, one round further each time, at last those of the quarter finals
    const int Fill = 0, MayReady = 1, Waits = 2, Start = 3, Later = 4, Out = 5, Champion = 6;
    static byte[] AskCup(byte[] d, IPAddress from)
    {
        if (d.Length < 16 || Often(asked, from, 6000, 1)) return null; Player p; lock (online) if (!online.TryGetValue(Be(d, 4), out p) || p.ip != Num4(from)) return null; if (!Clean(d, p.pid, p.name)) { Throw(p); return null; }
        lock (lk)
        {
            Lobby l; if (!lobbies.TryGetValue(p.lobby, out l) || l.cup == null) return null; var c = l.cup; int rdy = d[8], started = d[10], me = 255, act, tok = 0, own = 255, left = 0; bool idle = d[9] == 1; if (idle) p.seen = DateTime.UtcNow; var here = Here(l.id); int size = Math.Min(8, c.size); var seats = new int[8]; var slots = Enumerable.Repeat(-1, 16).ToArray();
            if (c.phase == 0)
            {
                here = here.Take(c.size).ToList(); c.ready.RemoveWhere(x => here.All(y => y.pid != x)); if (!Enough(l, here.Count)) { if (c.ready.Count > 0) { c.ready.Clear(); c.NewTok(); } act = Fill; }
                else { if (rdy == c.tok) c.ready.Add(p.pid); else c.ready.Remove(p.pid); act = c.ready.Contains(p.pid) ? Waits : MayReady; if (here.All(x => c.ready.Contains(x.pid))) { Draw(l, here); c = l.cup; size = Math.Min(8, c.size); here = Here(l.id); } }
                tok = c.tok; me = here.IndexOf(p); if (me >= 8) { here.RemoveAt(me); here.Insert(7, p); me = 7; }
            }
            else act = Out;
            if (c.phase > 0)
            {
                int s = c.Seat(p.pid), k = s < 0 ? -1 : c.Next(s); own = k & 255;
                if (c.phase == 2 && c.slot[2 * c.size - 2] == s && s >= 0) act = Champion;
                else if (k < 0) act = Out;
                else if (!c.Open(k)) act = Later;
                else
                {
                    var x = c.m[k]; int other = c.pid[c.A(k) == s ? c.B(k) : c.A(k)];
                    if (x.live && idle && started == x.tok && (DateTime.UtcNow - x.at).TotalSeconds > 5) { Halt(c, k); Say("Turnier " + l.name + ": Match ohne Ergebnis, beide koennen neu starten"); }
                    if (!x.live) { if (rdy == x.tok) x.ready.Add(p.pid); else x.ready.Remove(p.pid); if (x.ready.Contains(p.pid) && x.ready.Contains(other) && x.broke == default(DateTime) && IsHere(l.id, other)) Go(l, k); }
                    act = x.live ? Start : x.ready.Contains(p.pid) ? Waits : MayReady; tok = x.tok; left = Math.Min(255, Left(l, x));
                }
                int last = (int)Math.Round(Math.Log(c.size, 2)) - (int)Math.Round(Math.Log(size, 2)), r = 0, off = 0; for (int q = k, n = c.size / 2; r < last && (k < 0 || q >= n); r++) { if (k >= 0) q -= n; off += 2 * n; n /= 2; }   // round r shows first
                int block = k < 0 ? 0 : (s >> r) / size; for (int i = 0; i < 8; i++) seats[i] = i < size ? c.slot[off + block * size + i] : -1; me = s < 0 ? -1 : Array.IndexOf(seats, s);
                for (int n = size, at = 0; n > 0; n /= 2) { for (int i = 0; i < n; i++) { int v = c.slot[off + block * n + i]; slots[at + i] = v < 0 ? -1 : Array.IndexOf(seats, v); } at += n; off += c.size >> r; r++; }
            }
            else for (int i = 0; i < size && i < here.Count; i++) slots[i] = i;
            var o = new List<byte> { 0xfe, 0xfd, (byte)'L', (byte)'3' }; o.AddRange(d.Skip(12).Take(4)); o.AddRange(new[] { (byte)c.phase, (byte)size, (byte)here.Count, (byte)me, (byte)act, (byte)tok, (byte)own, (byte)left }); foreach (int v in slots) o.Add((byte)v);
            for (int i = 0; i < 8; i++)
            {
                string n = ""; int f = 0, goals = 0; if (c.phase == 0) { if (i < here.Count) { n = here[i].name; f = c.ready.Contains(here[i].pid) ? 3 : 1; } }
                else if (seats[i] >= 0) { int s = seats[i], k = c.Next(s); n = c.name[s]; f = here.Any(x => x.pid == c.pid[s]) ? 1 : 0; if (k >= 0) { var x = c.m[k]; f |= (x.ready.Contains(c.pid[s]) ? 2 : 0) | (x.live ? 4 : 0); if (x.live && x.ga >= 0) goals = 1 + (c.A(k) == s ? x.ga : x.gb); } }
                o.AddRange(L1.GetBytes(Plain(n, i).PadRight(10, '\0'))); o.Add((byte)goals); o.Add((byte)f);
            }
            return o.ToArray();
        }
    }    // the letters of the mod: A to Z, digits, - . and space
    static string Plain(string s, int seat)
    {
        if (s == "") return ""; var b = new StringBuilder(); foreach (char c in s.Replace("ß", "ss").Normalize(NormalizationForm.FormD).ToUpperInvariant()) if (c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' || c == '.' || c == ' ') b.Append(c); else if (c == '_') b.Append('-');
        string r = b.ToString().Trim(); return r == "" ? "P" + (seat + 1) : r.Length > 10 ? r.Substring(0, 10) : r;
    }

    // ---- file: "T" lobby, phase, players, names, slots, victories. A running match has to be started again after a restart
    static void KeepCup(List<string> o, Lobby l) { var c = l.cup; if (c != null && c.phase > 0) o.Add(string.Join("\t", "T", l.id.ToString(), c.phase.ToString(), string.Join(" ", c.pid), string.Join(" ", c.name.Select(B64)), string.Join(" ", c.slot), Scores(c), string.Join(" ", c.gone), Whys(c))); }
    static string Whys(Cup c) { return string.Join(" ", c.m.Select(x => x.why == null ? "" : B64(Pack(x.why)))); }
    static void SetWhys(Cup c, string s) { var a = s.Split(' '); for (int k = 0; k < c.m.Length && k < a.Length; k++) if (a[k] != "") { int i = 0; c.m[k].why = Unpack(UnB64(a[k]), ref i) as Msg; } }
    static string Scores(Cup c) { return string.Join(" ", c.m.Select((x, k) => x.ga + "/" + x.gb + "/" + (c.A(k) < 0 ? 0 : Won(x, c.pid[c.A(k)])) + "/" + (c.B(k) < 0 ? 0 : Won(x, c.pid[c.B(k)])))); }   // goals and victories of both sides
    static Cup MakeCup(int phase, string pids, string names, string slots, string scores)   // null = cannot be right
    {
        int[] p = pids.Split(' ').Select(int.Parse).ToArray(), s = slots.Split(' ').Select(int.Parse).ToArray(); var n = names.Split(' ').Select(UnB64).ToArray(); if (!Sizes.Contains(p.Length) || n.Length != p.Length || s.Length != 2 * p.Length - 1 || s.Any(x => x < -1 || x >= p.Length)) return null; var c = new Cup(p.Length) { phase = phase, pid = p, name = n, slot = s };
        var g = scores.Split(' '); c.m = Enumerable.Range(0, c.size - 1).Select(k => new CupMatch { tok = c.NewTok(), done = s[c.size + k] >= 0, winner = s[c.size + k] }).ToArray(); for (int k = 0; k < c.m.Length && k < g.Length; k++) if (c.m[k].done) { var q = g[k].Split('/').Select(int.Parse).ToArray(); c.m[k].ga = q[0]; c.m[k].gb = q[1]; if (q.Length > 3 && c.A(k) >= 0 && c.B(k) >= 0) { c.m[k].got[p[c.A(k)]] = q[2]; c.m[k].got[p[c.B(k)]] = q[3]; } } return c;
    }
    static void LoadCup(string[] a)
    {
        Lobby l; if (a.Length < 8 || !lobbies.TryGetValue(int.Parse(a[1]), out l) || l.cup == null) return; var c = MakeCup(int.Parse(a[2]), a[3], a[4], a[5], a[6]); if (c == null || c.size > l.max) return; l.cup = c; foreach (string x in a[7].Split(' ')) if (x != "") c.gone.Add(int.Parse(x)); if (a.Length > 8) SetWhys(c, a[8]);
    }

    // ---- page: the bracket. Rows of a grid that are all as high as the highest one, so each match stands exactly between the two before it
    static readonly string[] Rounds = { "Finale", "Halbfinale", "Viertelfinale", "Achtelfinale", "Letzte 32", "Letzte 64" };
    static string RoundNow(Cup c) { int k = Array.FindIndex(c.m, x => !x.done), n = c.size / 2, r = (int)Math.Round(Math.Log(n, 2)); while (k >= n && r > 0) { k -= n; n /= 2; r--; } return T(Rounds[r]); }
    static string Waiting(Lobby l, int here)
    {
        int need = (l.part ? MinPart : l.cup.size) - here; if (need > 0) return need == 1 ? T("Es fehlt noch 1 Spieler. Danach können alle auf „Bereit“ drücken.") : T("Es fehlen noch {0} Spieler. Danach können alle auf „Bereit“ drücken.", need);
        return T(l.part && here < l.max ? "Sobald alle Anwesenden bereit sind, wird ausgelost. Bereit: {0} von {1}." : "Alle sind da. Sobald alle bereit sind, wird ausgelost. Bereit: {0} von {1}.", l.cup.ready.Count, here);
    }
    static string CupPage(Lobby l)
    {
        var c = l.cup; if (c.phase > 0) return Bracket(c, l.series, l); var here = Here(l.id);
        return "<h2>" + T("Turnier für {0} Spieler", c.size) + "</h2><p>" + Waiting(l, here.Count) + "</p><p class=tags>" + string.Concat(here.Take(c.size).Select(p => "<span class='tag" + (c.ready.Contains(p.pid) ? " on" : "") + "'>" + H(p.name) + (c.ready.Contains(p.pid) ? ": " + T("bereit") : "") + "</span>")) + "</p>";
    }
    static string Bracket(Cup c, int series, Lobby l)   // l: null for one of the past
    {
        var b = new StringBuilder(); int R = (int)Math.Round(Math.Log(c.size, 2)), k = 0; string now = c.phase == 1 ? RoundNow(c) : ""; if (c.phase == 2) b.Append("<p class=win>" + T("Turniersieger") + Sep + "<b>" + H(c.Best) + "</b></p>");
        b.Append("<div class=wide tabindex=0 role=group aria-label='" + H(T("Turnierbaum")) + "'><div class=cup style='grid-template-columns:repeat(" + R + ",minmax(165px,1fr));grid-template-rows:auto;min-width:" + (R * 197 - 32) + "px'>"); for (int r = 0; r < R; r++) b.Append("<h3 style='grid-area:1/" + (r + 1) + "'" + (T(Rounds[R - 1 - r]) == now ? " class=on" : "") + ">" + T(Rounds[R - 1 - r]) + "</h3>");
        for (int r = 0, n = c.size / 2, span = 1; n > 0; r++, n /= 2, span *= 2) for (int i = 0; i < n; i++, k++)
            {
                var x = c.m[k]; b.Append("<div class='cell" + (n == 1 ? "" : i % 2 == 0 ? " dn" : " up") + (r > 0 ? " in" : "") + "' style='grid-area:" + (2 + i * span) + "/" + (r + 1) + "/span " + span + "'><div class='match" + (x.live ? " live" : "") + "'>");
                foreach (int s in new[] { c.A(k), c.B(k) })
                {
                    if (s < 0) { b.Append("<div class='side lost'><span>" + T(c.Bye(k) ? "Freilos" : "offen") + "</span></div>"); continue; } int g = s == c.A(k) ? x.ga : x.gb, w = Won(x, c.pid[s]); bool set = series > 1 && (x.live || x.got.Count > 0);   // in a series the victories count, the goals stand small before them
                    b.Append("<div class='side" + (x.done ? x.winner == s ? " won" : " lost" : "") + "'><span>" + H(c.name[s]) + "</span>" + (!x.done && l != null && !IsHere(l.id, c.pid[s]) ? "<small>" + T("nicht da") + "</small>" : "") + (set && x.live && g >= 0 ? "<small>" + (g == 1 ? T("1 Tor") : T("{0} Tore", g)) + "</small>" : "") + (set ? "<b>" + w + "</b>" : g < 0 ? "" : "<b>" + g + "</b>") + "</div>");
                }
                if (x.live) b.Append("<div class='st on'>" + (x.begun ? series > 1 ? T("Live, Spiel {0}", x.got.Values.Sum() + 1) : T("Live") : T("Startet")) + "</div>"); else if (l != null && c.Open(k)) { int left = Left(l, x); b.Append("<div class=st>" + T("Bereit: {0} von 2", x.ready.Count) + (left > 0 ? " · " + T("{0} Min.", left) : "") + "</div>"); } else if (x.done && x.why != null) b.Append("<div class=st>" + H(Up(Read(x.why))) + "</div>");
                b.Append("</div></div>");
            }
        return b + "</div></div>";
    }
    // for admin and moderators: decide a match, start again
    static string Steer(Lobby l, Session me)
    {
        var c = l.cup; string hid = "<input type=hidden name=form value='" + me.form + "'><input type=hidden name=id value='" + l.id + "'>"; var b = new StringBuilder(); if (c.phase == 0) { int n = Here(l.id).Count; b.Append("<section class=card><h2>" + T("Turnier starten") + "</h2>" + (n < MinPart ? "<p class=dim>" + T("Dafür müssen mindestens {0} Spieler in der Lobby sein.", MinPart) + "</p>" : "<form method=post action='/turnier'>" + hid + "<input type=hidden name=was value=los><p>" + T("Lost sofort aus, mit allen, die gerade da sind, auch wenn noch nicht alle bereit sind. Fehlende Plätze werden zu Freilosen.") + "</p><button>" + T("Jetzt mit {0} Spielern starten", Math.Min(n, c.size)) + "</button></form>") + "</section>"); } b.Append("<section class=card><h2>" + T("Offene Matches") + "</h2>"); int open = 0; for (int k = 0; k < c.m.Length; k++) if (c.Open(k))
                {
                    var x = c.m[k]; string p = H(c.name[c.A(k)]), q = H(c.name[c.B(k)]); if (open++ == 0) b.Append("<ul class=who>"); b.Append("<li><div>" + T("{0} gegen {1}", "<b>" + p + "</b>", "<b>" + q + "</b>") + " <span class=dim>" + (x.live ? x.begun ? T("läuft") + (x.ga >= 0 ? ", " + x.ga + " : " + x.gb : "") : T("Startet") : T("Bereit: {0} von 2", x.ready.Count)) + "</span></div><form method=post action='/turnier' class=act>" + hid + "<input type=hidden name=match value='" + k + "'><select name=was aria-label='" + H(T("Eingreifen")) + "'><option value=''>" + T("Eingreifen") + " …<option value=a>" + T("{0} kommt weiter", p) + "<option value=b>" + T("{0} kommt weiter", q) + "<option value=neu>" + T("Match neu starten") + "</select><button class=quiet>OK</button></form></li>");
                }
        b.Append(open > 0 ? "</ul>" : "<p class=dim>" + T(c.phase == 0 ? "Das Turnier hat noch nicht begonnen." : "Das Turnier ist beendet.") + "</p>"); b.Append("</section><section class=card>" + CupPage(l) + "</section><form method=post action='/turnier' class=card>" + hid + "<input type=hidden name=was value=turnier><h2>" + T("Neues Turnier") + "</h2><label class=check><input type=checkbox name=sicher value=1 required> " + T("Turnier verwerfen und neu beginnen. Alle, die in der Lobby sind, bleiben da. Beendete Turniere stehen weiter in der Ruhmeshalle") + "</label><button class=red>" + T("Neu beginnen") + "</button></form>"); return b.ToString();
    }
    static void CupPost(Func<string, string> v, Session me)
    {
        int id, k; lock (lk)
        {
            Lobby l; if (!int.TryParse(v("id"), out id) || !lobbies.TryGetValue(id, out l) || l.cup == null) return; var c = l.cup; if (v("was") == "turnier") { if (v("sicher") == "1") { l.cup = new Cup(l.max) { tok = c.NewTok() }; dirty = true; Say("Turnier " + l.name + ": beginnt neu"); Act(me, "Turnier „{0}“ verworfen und neu begonnen", l.name); me.flash = "<p>" + T("Das Turnier beginnt von vorn.") + "</p>"; } return; }
            if (v("was") == "los") { var here = Here(l.id).Take(c.size).ToList(); if (c.phase != 0 || here.Count < MinPart) { me.flash = "<p class=bad>" + T("Dafür müssen mindestens {0} Spieler in der Lobby sein.", MinPart) + "</p>"; return; } Draw(l, here); Act(me, "Turnier „{0}“ mit {1} Spielern gestartet", l.name, here.Count); me.flash = "<p>" + T("Das Turnier ist ausgelost.") + "</p>"; return; }
            if (!int.TryParse(v("match"), out k) || k < 0 || k >= c.m.Length || !c.Open(k)) { me.flash = "<p class=bad>" + T("Dieses Match ist schon entschieden.") + "</p>"; return; } string p = c.name[c.A(k)], q = c.name[c.B(k)];
            if (v("was") == "neu") { Halt(c, k); var z = c.m[k]; z.broke = default(DateTime); z.quit = 0; z.begun = false; z.ga = z.gb = -1; z.wins.Clear(); z.got.Clear(); Act(me, "Turnier „{0}“: {1} gegen {2} neu gestartet", l.name, p, q); me.flash = "<p>" + T("{0} gegen {1} wird neu gestartet, sobald beide bereit sind.", H(p), H(q)) + "</p>"; }
            else if (v("was") == "a" || v("was") == "b") { int s = v("was") == "a" ? c.A(k) : c.B(k); c.m[k].why = Mk("Von {0} entschieden", me.name); Win(l, k, s); Act(me, "Turnier „{0}“: {1} gegen {2} entschieden, {3} kommt weiter", l.name, p, q, c.name[s]); me.flash = "<p>" + T("{0} kommt weiter", H(c.name[s])) + ".</p>"; CupGone(l); }
        }
    }
}
