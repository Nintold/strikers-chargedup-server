// What has been: finished tournaments with their bracket, the last results, and a table over all lobbies. Of lobbies whose scores are not
// public only the staff sees anything here, and they do not count for the table
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

static partial class NetServer
{
    class Past { public int id, series; public bool open; public string name, line; public DateTime at; public Cup cup; }
    class Result { public int id, a, b, ga, gb; public bool open; public string lobby, na, nb; public DateTime at; }   // a has won
    class Total { public int pid, games, wins, goals, against, cups; public string name; public DateTime at; }
    static readonly List<Past> pasts = new List<Past>(); static readonly List<Result> results = new List<Result>(); static readonly Dictionary<int, Total> totals = new Dictionary<int, Total>(); static int pastIds, resultIds;   // under lk
    const int MaxPast = 100, MaxResults = 500, MaxTotals = 5000;

    static Total TotalOf(int pid, string name)
    {
        Total t; if (!totals.TryGetValue(pid, out t)) { if (totals.Count >= MaxTotals) totals.Remove(totals.Values.OrderBy(x => x.at).First().pid); totals[pid] = t = new Total { pid = pid }; } t.name = name; t.at = DateTime.UtcNow; return t;
    }
    static void Add(Result r, int n)
    {
        if (!r.open) return; var none = new Total(); var w = n > 0 || totals.ContainsKey(r.a) ? TotalOf(r.a, r.na) : none; var l = n > 0 || totals.ContainsKey(r.b) ? TotalOf(r.b, r.nb) : none; w.games = Math.Max(0, w.games + n); w.wins = Math.Max(0, w.wins + n); l.games = Math.Max(0, l.games + n); w.goals = Math.Max(0, w.goals + n * r.ga); w.against = Math.Max(0, w.against + n * r.gb); l.goals = Math.Max(0, l.goals + n * r.gb); l.against = Math.Max(0, l.against + n * r.ga);
    }
    // the winner's game has just told its victory (NetRank.cs); opponent and goals come from the running match (NetAdmin.cs), once for each
    static void Played(Player me)
    {
        int foe, own, other; lock (live) { Live v; if (!live.TryGetValue(me.pid, out v) || v.foe == 0 || (DateTime.UtcNow - v.at).TotalMinutes > 10 || !v.used.Add(-1)) return; foe = v.foe; own = v.own; other = v.other; }
        string name = NameOfPid(foe); lock (lk)
        {
            Lobby l; if (!lobbies.TryGetValue(me.lobby, out l)) return; var r = new Result { id = ++resultIds, a = me.pid, b = foe, na = me.name, nb = name, ga = own, gb = other, open = l.tree, lobby = l.name, at = DateTime.UtcNow };
            results.Add(r); if (results.Count > MaxResults) results.RemoveAt(0); Add(r, 1); dirty = true;
        }
    }
    static void CupOver(Lobby l)
    {
        var c = l.cup; int s = c.slot[2 * c.size - 2]; var p = new Past { id = ++pastIds, name = l.name, series = l.series, open = l.tree, at = DateTime.UtcNow, cup = c }; p.line = Filed(p);
        pasts.Add(p); if (pasts.Count > MaxPast) pasts.RemoveAt(0); if (p.open && s >= 0) TotalOf(c.pid[s], c.name[s]).cups++; dirty = true;
    }

    // ---- file: "A" tournaments, "Q" results, "Z" table
    static string Filed(Past p) { var c = p.cup; return string.Join("\t", "A", p.id.ToString(), p.at.Ticks.ToString(), B64(p.name), p.series.ToString(), p.open ? "1" : "0", string.Join(" ", c.pid), string.Join(" ", c.name.Select(B64)), string.Join(" ", c.slot), Scores(c), Whys(c)); }
    static void KeepHall(List<string> o)
    {
        lock (lk)
        {
            foreach (var p in pasts) o.Add(p.line); foreach (var r in results) o.Add(string.Join("\t", "Q", r.id.ToString(), r.at.Ticks.ToString(), B64(r.lobby), r.open ? "1" : "0", r.a.ToString(), B64(r.na), r.b.ToString(), B64(r.nb), r.ga.ToString(), r.gb.ToString()));
            foreach (var t in totals.Values) o.Add(string.Join("\t", "Z", t.pid.ToString(), B64(t.name), t.games.ToString(), t.wins.ToString(), t.goals.ToString(), t.against.ToString(), t.cups.ToString(), t.at.Ticks.ToString()));
        }
    }
    static void LoadHall(string[] a)
    {
        if (a[0] == "A" && a.Length == 11)
        {
            var c = MakeCup(2, a[6], a[7], a[8], a[9]); if (c == null) return; SetWhys(c, a[10]);
            var p = new Past { id = int.Parse(a[1]), at = new DateTime(long.Parse(a[2]), DateTimeKind.Utc), name = UnB64(a[3]), series = int.Parse(a[4]), open = a[5] == "1", cup = c }; p.line = Filed(p); pasts.Add(p); pastIds = Math.Max(pastIds, p.id);
        }
        else if (a[0] == "Q" && a.Length == 11) { var r = new Result { id = int.Parse(a[1]), at = new DateTime(long.Parse(a[2]), DateTimeKind.Utc), lobby = UnB64(a[3]), open = a[4] == "1", a = int.Parse(a[5]), na = UnB64(a[6]), b = int.Parse(a[7]), nb = UnB64(a[8]), ga = int.Parse(a[9]), gb = int.Parse(a[10]) }; results.Add(r); resultIds = Math.Max(resultIds, r.id); }
        else if (a[0] == "Z" && a.Length == 9) { var t = new Total { pid = int.Parse(a[1]), name = UnB64(a[2]), games = int.Parse(a[3]), wins = int.Parse(a[4]), goals = int.Parse(a[5]), against = int.Parse(a[6]), cups = int.Parse(a[7]), at = new DateTime(long.Parse(a[8]), DateTimeKind.Utc) }; totals[t.pid] = t; }
    }

    // ---- pages
    static string LobbyName(string n) { return n == "Offener Bereich" ? T(n) : n; }
    static string Drop(Session me, string was, int id, string text) { return me == null ? "" : "<form method=post action='/verlauf' class=act><input type=hidden name=form value='" + me.form + "'><input type=hidden name=was value=" + was + "><input type=hidden name=id value='" + id + "'><button class=quiet>" + T(text) + "</button></form>"; }
    static string HallPage(Session me)
    {
        var b = new StringBuilder(); lock (lk)
        {
            var cups = pasts.Where(x => x.open || me != null).Reverse().ToArray(); b.Append("<section class=card><h2>" + T("Turniere") + "</h2>"); if (cups.Length == 0) b.Append("<p class=dim>" + T("Noch ist kein Turnier zu Ende gegangen.") + "</p>");
            else b.Append("<div class=wide><table><tr><th>" + T("Datum") + "<th>" + T("Turnier") + "<th>" + T("Sieger") + "<th>" + T("Teilnehmer") + "</tr>" + string.Concat(cups.Select(x => "<tr><td>" + Day(x.at.ToLocalTime()) + "<td><a href='/verlauf/" + x.id + "'>" + H(LobbyName(x.name)) + "</a>" + (x.open ? "" : " <span class=dim>(" + T("nur für euch sichtbar") + ")</span>") + "<td><b>" + H(x.cup.Best) + "</b><td>" + x.cup.pid.Count(y => y != 0) + "</tr>")) + "</table></div>");
            var top = totals.Values.Where(x => x.games > 0 || x.cups > 0).OrderByDescending(x => x.cups).ThenByDescending(x => x.wins).ThenBy(x => x.games).ThenByDescending(x => x.goals - x.against).ThenBy(x => x.at).Take(50).ToArray(); int n = 0;
            b.Append("</section><section class=card><h2>" + T("Bestenliste") + "</h2><p class=dim>" + T("Aus allen öffentlichen Lobbys zusammen. Anders als die Ranglisten beginnt sie nie von vorn.") + "</p>"); if (top.Length == 0) b.Append("<p class=dim>" + T("Noch hat hier niemand gespielt.") + "</p>");
            else b.Append("<div class=wide><table><tr><th>#<th>" + T("Spieler") + "<th>" + T("Turniersiege") + "<th>" + T("Siege") + "<th>" + T("Spiele") + "<th>" + T("Tore") + (me == null ? "" : "<th>") + "</tr>" + string.Concat(top.Select(x => "<tr" + (n < 3 ? " class=top3" : "") + "><td>" + ++n + "<td>" + H(x.name) + "<td>" + x.cups + "<td>" + x.wins + "<td>" + x.games + "<td>" + x.goals + "&nbsp;:&nbsp;" + x.against + (me == null ? "" : "<td>" + Drop(me, "spieler", x.pid, "Entfernen")) + "</tr>")) + "</table></div>");
            var last = results.Where(x => x.open || me != null).Reverse().Take(50).ToArray(); b.Append("</section><section class=card><h2>" + T("Letzte Ergebnisse") + "</h2>"); if (last.Length == 0) b.Append("<p class=dim>" + T("Noch hat hier niemand gespielt.") + "</p>");
            else b.Append("<ul class=res>" + string.Concat(last.Select(x => "<li><span><b>" + H(x.na) + "</b></span><b>" + x.ga + " : " + x.gb + "</b><span>" + H(x.nb) + "</span><small>" + Day(x.at.ToLocalTime(), true) + ", " + H(LobbyName(x.lobby)) + (x.open ? "" : " (" + T("nur für euch sichtbar") + ")") + "</small>" + Drop(me, "spiel", x.id, "Entfernen") + "</li>")) + "</ul>");
        }
        return b + "</section>";
    }
    static string PastPage(int id, Session me)
    {
        lock (lk)
        {
            var p = pasts.FirstOrDefault(x => x.id == id && (x.open || me != null)); if (p == null) return null; int n = p.cup.pid.Count(y => y != 0);
            return Page(LobbyName(p.name), "<section class=card><p>" + T("Turnier vom {0} mit {1} Spielern", Day(p.at.ToLocalTime()), n) + "</p>" + Bracket(p.cup, p.series, null) + "</section>" + Drop(me, "turnier", p.id, "Dieses Turnier aus dem Verlauf löschen"), me, 0, "verlauf", 2, up: "<a href='/verlauf'>← " + T("Ruhmeshalle") + "</a>");
        }
    }
    static void HallPost(Func<string, string> v, Session me)
    {
        int id; if (!int.TryParse(v("id"), out id)) return; string gone = "<p>" + T("Der Eintrag ist gelöscht.") + "</p>"; lock (lk)
        {
            if (v("was") == "turnier") { var p = pasts.FirstOrDefault(x => x.id == id); if (p == null) return; pasts.Remove(p); int s = p.cup.slot[2 * p.cup.size - 2]; Total t; if (p.open && s >= 0 && totals.TryGetValue(p.cup.pid[s], out t)) t.cups = Math.Max(0, t.cups - 1); Act(me, "Turnier „{0}“ mit Sieger {1} aus dem Verlauf gelöscht", p.name, p.cup.Best); }
            else if (v("was") == "spiel") { var r = results.FirstOrDefault(x => x.id == id); if (r == null) return; results.Remove(r); Add(r, -1); Act(me, "Ergebnis {0} gegen {1}, {2} : {3}, aus dem Verlauf gelöscht", r.na, r.nb, r.ga, r.gb); }
            else if (v("was") == "spieler") { Total t; if (!totals.TryGetValue(id, out t)) return; totals.Remove(id); Act(me, "{0} aus der Bestenliste entfernt (Spieler {1})", t.name, id); }
            else return; dirty = true; me.flash = gone;
        }
    }
}
