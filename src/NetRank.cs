// Ranking of the server, one for each lobby: what the game shows and what the pages show comes from the same entries.
// The game also takes name and region of its friends from here. Numbers of the protocol in little endian, inside an entry in big endian
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

static partial class NetServer
{
    class Entry { public int lobby, cat, pid, region, score; public byte[] data; public DateTime at; }
    static readonly Dictionary<string, Entry> ranks = new Dictionary<string, Entry>(); const int Daily = 1;   // categories 0 and 2 season (alike), 1 today
    static int Le(byte[] x, int i) { return i + 4 <= x.Length ? BitConverter.ToInt32(x, i) : 0; }
    static string RankId(int lobby, int cat, int pid) { return lobby + "/" + cat + "/" + pid; }

    // ---- an entry: day, month, year (2), wins (4), defeats (12), name (from 14, ten letters), Mii, and from 112 on a check over all that
    static readonly byte[] RankKey = Encoding.ASCII.GetBytes("strikers controller mod: ranking");   // ours: the mod gives it to the game when an own server is chosen (src\srv.s)
    static int Num(Entry e, int i) { return e == null || e.data.Length < i + 4 ? 0 : Be(e.data, i); }
    static byte[] Made(byte[] d, int wins, int lost, DateTime day)
    {
        if (d.Length != 128) return d; d = (byte[])d.Clone(); Be(wins).CopyTo(d, 4); Be(lost).CopyTo(d, 8); d[0] = (byte)day.Day; d[1] = (byte)day.Month; d[2] = (byte)(day.Year >> 8); d[3] = (byte)day.Year;
        using (var h = new HMACMD5(RankKey)) h.ComputeHash(d, 0, 112).CopyTo(d, 112); return d;
    }
    static DateTime DayOf(byte[] d) { try { return new DateTime(d[2] << 8 | d[3], d[1], d[0]); } catch (Exception) { return DateTime.Today; } }
    static string NameOf(Entry e) { if (e.data.Length < 34) return "?"; string s = Encoding.BigEndianUnicode.GetString(e.data, 14, 20); int i = s.IndexOf('\0'); s = new string((i < 0 ? s : s.Substring(0, i)).Where(c => !char.IsControl(c) && !char.IsSurrogate(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()); return s == "" ? "?" : s; }
    static List<Entry> Table(int lobby, int cat) { lock (ranks) return ranks.Values.Where(e => e.lobby == lobby && e.cat == cat).OrderByDescending(e => e.score).ThenByDescending(e => Num(e, 4)).ThenBy(e => e.at).ThenBy(e => e.pid).ToList(); }

    static string Rank(string path, IPAddress from)
    {
        bool put = path.Contains("put2"); string none = put ? "done" : new string('\0', 12); int i = path.IndexOf("data="); if (i < 0) return none;
        byte[] x; try { x = Convert.FromBase64String(path.Substring(i + 5).Split('&')[0].Replace('-', '+').Replace('_', '/')); } catch (FormatException) { return none; }
        return x.Length < 28 ? none : put ? PutRank(x, from) : GetRank(x, from);
    }

    // check, player, length, region, category, score, size, data. The game sends its sums, not what is new. After a reset, or with the sums
    // of another lobby in its head, they do not go on from ours: then only the difference to what it has sent before counts
    static string PutRank(byte[] x, IPAddress from)
    {
        int n = Le(x, 24); if (n < 0 || n > 1000 || 28 + n > x.Length) return "error"; int cat = Le(x, 16), who = Le(x, 4); Player me; lock (online) online.TryGetValue(who, out me); if (me == null || me.ip != IPAddress.NetworkToHostOrder(BitConverter.ToInt32(from.GetAddressBytes(), 0)) || me.lobby < 0) return "error";
        var e = new Entry { lobby = me.lobby, cat = cat, pid = who, region = Le(x, 12), score = Le(x, 20), data = x.Skip(28).Take(n).ToArray(), at = DateTime.UtcNow }; if (n != 128) return "error";
        bool refused = false, won = false; lock (ranks)
        {
            Entry old; string id = RankId(e.lobby, cat, who); if (!ranks.TryGetValue(id, out old) && (ranks.Values.Count(o => o.pid == who) >= 90 || ranks.Values.Count(o => o.lobby == e.lobby) >= 3 * MaxStats)) return "error";
            if (cat == Daily && old != null && DayOf(old.data) != DayOf(e.data)) old = null;
            int[] now = { e.score, Num(e, 4), Num(e, 8) }, was = old == null ? null : new[] { old.score, Num(old, 4), Num(old, 8) }, sent; me.sent.TryGetValue(cat, out sent); int[] none0 = new int[3], from0 = sent, d = Step(now, sent); if (d == null) { from0 = was; d = Step(now, was); if (d == null && sent == null && me.given.TryGetValue(cat, out from0)) d = Step(now, from0); } bool little = now[1] + now[2] <= 1;
            if (d == null) d = little && (was == null || now[1] + now[2] > 0) ? now : none0; if (d == now || d == none0) from0 = none0; me.sent[cat] = now; if (was == null) was = new int[3];   // counts from the start again, or something that is not from here
            string doubt = d[1] > 0 ? Doubt(who, cat) : null; if (doubt != null) { Remark(who, me.name, Mk("{0}, nicht gewertet", Mk(doubt)), 0); refused = true; } won = d[1] > 0 && !refused;
            if (!refused) { int[][] f; if (d[1] + d[2] > 0) me.from[cat] = new[] { from0, was }; else if (d.Any(v => v != 0) && me.from.TryGetValue(cat, out f)) { d = now.Select((v, i) => v - f[0][i]).ToArray(); was = f[1]; }
            e.score = Math.Max(0, was[0] + d[0]); e.data = Made(e.data, Math.Max(0, was[1] + d[1]), Math.Max(0, was[2] + d[2]), DayOf(e.data)); if (d.All(v => v == 0) && old != null) e.at = old.at; ranks[id] = e;
            Log("rank", "put " + who + " lobby " + e.lobby + " category " + cat + " sent " + string.Join("/", now) + " kept " + e.score + "/" + Num(e, 4) + "/" + Num(e, 8)); dirty = true; }
        }
        if (cat == 0 && won) Played(me);
        if (cat == 0) CupResult(e.lobby, who, Le2(x), refused ? 0 : me.series / 2 + 1);
        return "done";
    }
    static int Le2(byte[] x) { return Be(x, 32); }   // victories as the game has sent them
    // one match more, or the end of it: when a match begins the game enters a defeat and takes off 5 points (not below 0), at the end it
    // sends the real result, reckoned from before the match
    static int[] Step(int[] a, int[] b) { if (b == null) return null; int g = a[1] + a[2] - b[1] - b[2], w = a[1] - b[1], s = a[0] - b[0]; return g < 0 || g > 2 || w < 0 || w > 2 || s < (a[2] > b[2] ? -1000 : 0) || s > 1000 ? null : new[] { s, w, a[2] - b[2] }; }

    // check, player, length, region, category, kind, size, order, how many, not older than (minutes), friends
    static string GetRank(byte[] x, IPAddress from)
    {
        int pid = Le(x, 4), cat = Le(x, 16), kind = Le(x, 20), size = Le(x, 24), since = kind == 0 ? Le(x, 32) : Le(x, 36), max = Math.Max(0, Math.Min(100, Le(x, 32))), lobby = Own(pid, from) ? LobbyOf(pid.ToString()) : 0; bool down = Le(x, 28) == 1;
        var l = Table(lobby, cat).Where(e => cat != Daily || since <= 0 || (DateTime.UtcNow - e.at).TotalMinutes <= since).ToList(); if (!down) l.Reverse(); int me = l.FindIndex(e => e.pid == pid);
        var rows = l.Select((e, i) => new KeyValuePair<int, Entry>(i + 1, e)).ToList(); var o = new List<byte>(); Action<int> put = v => o.AddRange(BitConverter.GetBytes(v));
        if (kind == 0) { put(0); put(me + 1); put(l.Count); return L1.GetString(o.ToArray()); }                   // own place
        if (kind == 2) rows = me < 0 ? new List<KeyValuePair<int, Entry>>() : rows.Skip(Math.Max(0, me - max / 2)).ToList();   // places around the own one
        if (kind == 3)   // friends; those without an entry here with nothing but their name
        {
            var fr = new HashSet<int> { pid }; for (int i = 40; i + 4 <= Math.Min(x.Length, 28 + size); i += 4) if (Le(x, i) != 0 && fr.Count < 100) fr.Add(Le(x, i)); rows = rows.Where(e => fr.Contains(e.Value.pid)).ToList();
            foreach (int f in fr.Where(y => y != pid && rows.All(r => r.Value.pid != y)).ToArray()) { Entry any; lock (ranks) any = ranks.Values.FirstOrDefault(e => e.pid == f); if (any != null) rows.Add(new KeyValuePair<int, Entry>(l.Count + 1, new Entry { lobby = lobby, cat = cat, pid = f, region = any.region, data = Made(any.data, 0, 0, DateTime.Now), at = any.at })); }
        }
        rows = rows.Take(max).ToList(); lock (online) { Player p; var own = rows.Where(e => e.Value.pid == pid).Select(e => e.Value).FirstOrDefault(); if (own != null && online.TryGetValue(pid, out p) && !p.given.ContainsKey(cat)) p.given[cat] = new[] { own.score, Num(own, 4), Num(own, 8) }; }
        put(kind); put(rows.Count); put(l.Count);
        foreach (var e in rows)
        {   // the server says when a season ends: for the game every entry is from today, so that its own calendar stays out of it
            byte[] d = cat == Daily ? e.Value.data : Made(e.Value.data, Num(e.Value, 4), Num(e.Value, 8), DateTime.Now); put(e.Key); put(e.Value.pid); put(e.Value.score); put(e.Value.region); put((int)(DateTime.UtcNow - e.Value.at).TotalMinutes); put(d.Length); o.AddRange(d);
        }
        Log("rank", "kind " + kind + " category " + cat + " lobby " + lobby + ": " + rows.Count + " rows " + string.Join(" ", rows.Select(e => e.Value.pid + "=" + e.Value.score + "/" + Num(e.Value, 4) + "/" + Num(e.Value, 8)))); return L1.GetString(o.ToArray());
    }

    // ---- end of a season, by the clock or by hand: who is here starts at zero, the others are gone. The first three stay to be read
    static void ResetRank(Lobby l)
    {
        var top = Table(l.id, 0).Where(e => Num(e, 4) + Num(e, 8) > 0).Take(3).ToArray(); if (top.Length > 0) l.last = DateTime.Now.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) + ": " + string.Join(", ", top.Select((e, i) => (i + 1) + ". " + NameOf(e) + " (" + e.score + ")"));
        HashSet<int> here; lock (online) here = new HashSet<int>(online.Values.Where(x => x.lobby == l.id).Select(x => { foreach (var f in x.from.Values) f[1] = new int[3]; return x.pid; }));
        lock (ranks) foreach (var k in ranks.Where(e => e.Value.lobby == l.id).ToArray()) if (here.Contains(k.Value.pid)) ranks[k.Key] = new Entry { lobby = l.id, cat = k.Value.cat, pid = k.Value.pid, region = k.Value.region, at = DateTime.UtcNow, data = Made(k.Value.data, 0, 0, DateTime.Now) }; else ranks.Remove(k.Key);
        dirty = true; Say("Rangliste zurueckgesetzt: " + l.name);
    }
    static void Seasons() { lock (lk) foreach (var l in lobbies.Values.Where(x => x.days > 0 && x.next <= DateTime.Now)) { ResetRank(l); while (l.next <= DateTime.Now) l.next = l.next.AddDays(l.days); } }

    // ---- file: "E" lobby, category, player, region, score, time, data. Before v27 "R" had one ranking for all, "S" what the pages showed
    static readonly List<Entry> oldRanks = new List<Entry>(); static readonly List<string[]> oldStats = new List<string[]>();
    static void LoadRank(string[] a)
    {
        int k = a[0] == "E" ? 1 : 0; var e = new Entry { lobby = k == 0 ? 0 : int.Parse(a[1]), cat = int.Parse(a[1 + k]), pid = int.Parse(a[2 + k]), region = int.Parse(a[3 + k]), score = int.Parse(a[4 + k]), at = new DateTime(long.Parse(a[5 + k]), DateTimeKind.Utc), data = Convert.FromBase64String(a[6 + k]) };
        e.data = Made(e.data, Num(e, 4), Num(e, 8), DayOf(e.data)); if (k == 0) oldRanks.Add(e); else ranks[RankId(e.lobby, e.cat, e.pid)] = e;
    }
    static void OldRank()   // the numbers of the pages count, with name and Mii from the old entries
    {
        if (oldRanks.Count == 0 && oldStats.Count == 0) return; System.IO.File.Copy(dataFile, dataFile + ".vor-v27", true);
        if (oldStats.Count == 0) foreach (var e in oldRanks) ranks[RankId(0, e.cat, e.pid)] = e;
        foreach (var s in oldStats)
        {
            int lobby = int.Parse(s[1]), pid = int.Parse(s[2]), games = int.Parse(s[4]), wins = int.Parse(s[5]); var like = oldRanks.FirstOrDefault(e => e.pid == pid && e.cat == 2) ?? oldRanks.FirstOrDefault(e => e.pid == pid); if (like == null || !lobbies.ContainsKey(lobby)) continue;
            foreach (int cat in new[] { 0, 2 }) ranks[RankId(lobby, cat, pid)] = new Entry { lobby = lobby, cat = cat, pid = pid, region = like.region, score = int.Parse(s[6]), at = like.at, data = Made(like.data, wins, Math.Max(0, games - wins), DateTime.Now) };
        }
        dirty = true;
    }
    static void KeepRank(List<string> o) { lock (ranks) foreach (var x in ranks.Values) o.Add(string.Join("\t", "E", x.lobby.ToString(), x.cat.ToString(), x.pid.ToString(), x.region.ToString(), x.score.ToString(), x.at.Ticks.ToString(), Convert.ToBase64String(x.data))); }
}
