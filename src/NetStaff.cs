// Who may change something in the browser: the admin (password from the window of the server) and moderators with passwords of their own that
// the admin makes. Everything they do is written down. And the title of the pages
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

static partial class NetServer
{
    // ---- passwords: 16 signs out of 64, that is 96 bits
    const string Small = "abcdefghijkmnpqrstuvwxyz", Big = "ABCDEFGHJKLMNPQRSTUVWXYZ", Digits = "23456789", Signs = "!#%+-=?@";
    static string NewPassword()
    {
        string all = Small + Big + Digits + Signs; using (var r = RandomNumberGenerator.Create()) while (true)
            {
                var b = new byte[16]; r.GetBytes(b); string p = new string(b.Select(x => all[x & 63]).ToArray());
                if (p.Count(x => Digits.IndexOf(x) >= 0) >= 2 && p.Count(x => Signs.IndexOf(x) >= 0) >= 2 && p.Any(x => Small.IndexOf(x) >= 0) && p.Any(x => Big.IndexOf(x) >= 0) && char.IsLetterOrDigit(p[0]) && char.IsLetterOrDigit(p[15])) return p;
            }
    }
    static bool Weak(string p) { return p.Length < 12 || !p.Any(char.IsDigit) || !p.Any(char.IsLetter); }
    static string password = "", passwordFile; static bool passwordFixed;   // fixed: comes from the environment
    static void LoadPassword()
    {
        passwordFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataFile)), "Strikers-Passwort.txt"); LoadBook(); string e = Environment.GetEnvironmentVariable("STRIKERS_PASSWORD"); if (!string.IsNullOrEmpty(e)) { password = e.Trim(); passwordFixed = true; return; }
        if (File.Exists(passwordFile)) password = File.ReadAllText(passwordFile).Trim();
        // up to v31 the server made ten small letters and digits, often without any digit: replaced once
        bool old = password.Length == 10 && password.All(c => "abcdefghkmnpqrstuvwxyz23456789".IndexOf(c) >= 0); if (password.Length >= 6 && !old) return;
        SetPassword(); madeNow = true; if (old) { Say("Das alte Admin-Passwort war zu kurz und wurde durch ein staerkeres ersetzt."); Act("Server", "Altes, kurzes Admin-Passwort durch ein neues ersetzt"); }
    }
    static bool madeNow;   // made at this very start: on a VPS there is no window, so it stands in the log this one time. Never one that was there before or that somebody has chosen himself
    static void SetPassword() { password = NewPassword(); File.WriteAllText(passwordFile, password + "\r\n"); }

    // ---- moderators. Of their passwords only a check sum is kept
    class Mod { public int id; public string name = "", salt = "", hash = ""; public DateTime at, last; }
    static readonly List<Mod> mods = new List<Mod>(); static int modIds; const string Brand = "Strikers Chargedup", Release = "1.0.0"; static string site = Brand, foot = "";   // under lk
    static string Hash(string salt, string p) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes("strikers moderator " + salt + " " + p))).Replace("-", ""); }
    static string Renew(Mod m) { string p = NewPassword(); m.salt = Secret(); m.hash = Hash(m.salt, p); m.last = default(DateTime); dirty = true; return p; }
    class Session { public string form, name = "Admin", flash = ""; public int mod = -1; public DateTime until; public bool Master { get { return mod < 0; } } }
    static readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
    static void EndSessions(int mod, string but) { lock (sessions) foreach (string x in sessions.Where(y => y.Value.mod == mod && y.Key != but).Select(y => y.Key).ToArray()) sessions.Remove(x); }
    static Session SignIn(string p)
    {
        if (p.Length > 200) return null; if (Equal(p, password)) return new Session();
        lock (lk) { Mod hit = null; foreach (var m in mods) if (Equal(Hash(m.salt, p), m.hash)) hit = m; if (hit == null) return null; hit.last = DateTime.UtcNow; dirty = true; return new Session { mod = hit.id, name = hit.name }; }
    }

    // ---- wrong passwords: five from one address, then a quarter of an hour nothing
    class Bad { public int n; public DateTime since, until; }
    static readonly Dictionary<IPAddress, Bad> bads = new Dictionary<IPAddress, Bad>(); const int MaxBad = 5, BadMinutes = 15;
    static readonly Pace now5 = new Pace();   // so many lines a minute, nobody can fill the book with that
    static int Blocked(IPAddress a) { lock (bads) { Bad b; return bads.TryGetValue(a, out b) && b.until > DateTime.UtcNow ? (int)Math.Ceiling((b.until - DateTime.UtcNow).TotalMinutes) : 0; } }
    static void Missed(IPAddress a)
    {
        bool shut; lock (bads)
        {
            var now = DateTime.UtcNow; if (bads.Count > 5000) foreach (var x in bads.Where(y => y.Value.until < now && (now - y.Value.since).TotalMinutes > BadMinutes).Select(y => y.Key).ToArray()) bads.Remove(x);
            Bad b; if (!bads.TryGetValue(a, out b) || (now - b.since).TotalMinutes > BadMinutes) bads[a] = b = new Bad { since = now }; b.n++; shut = b.n >= MaxBad; if (shut) { b.until = now.AddMinutes(BadMinutes); b.since = now; b.n = 0; }
        }
        if (shut && now5.Over(5)) return; if (shut) Act("Server", "Anmeldung für {0} {1} Minuten gesperrt, {2}-mal falsches Passwort", a, BadMinutes, MaxBad);
    }

    // ---- the book: a text file next to the data, only ever added to. The last ones are kept for the page. "text" is German, for the file;
    // "packed" the same as a pattern with its values, so that the page can show it in every language (NetText.cs)
    class Line { public DateTime at; public string who, text, packed = ""; }
    static string Words(Line x) { int i = 0; if (x.packed != "") try { var m = Unpack(x.packed, ref i) as Msg; if (m != null) return Read(m); } catch (Exception) { } return x.text; }
    static readonly List<Line> book = new List<Line>(); static string bookFile; const int MaxBook = 5000;
    static string One(string s, int max) { s = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray()); return s.Length > max ? s.Substring(0, max) + "…" : s; }
    static void Turn() { if (!File.Exists(bookFile) || new FileInfo(bookFile).Length <= 8000000) return; string old = Path.ChangeExtension(bookFile, ".alt.txt"); if (File.Exists(old)) File.Delete(old); File.Move(bookFile, old); }   // a full one is kept once more
    static void LoadBook()
    {
        bookFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataFile)), "Strikers-Protokoll.txt"); try
        {
            Turn();
            if (File.Exists(bookFile)) foreach (string l in File.ReadAllLines(bookFile, Encoding.UTF8)) { var a = l.Split('\t'); DateTime t; if (a.Length >= 3 && DateTime.TryParseExact(a[0], "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t)) book.Add(new Line { at = t, who = a[1], text = a[2], packed = a.Length > 3 ? a[3] : "" }); }
            if (book.Count > MaxBook) book.RemoveRange(0, book.Count - MaxBook);
        }
        catch (Exception e) { Say("Protokoll: " + e.Message); }
    }
    static void Act(string who, string text, params object[] a)
    {
        var m = Mk(text, a); int was = lang; lang = 0; string plain = Read(m); lang = was; var l = new Line { at = DateTime.Now, who = One(who, 40), text = One(plain, 1000), packed = One(Pack(m), 4000) }; lock (book)
        {
            book.Add(l); if (book.Count > MaxBook) book.RemoveAt(0); try { Turn(); File.AppendAllText(bookFile, l.at.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "\t" + l.who + "\t" + l.text + "\t" + l.packed + "\r\n", new UTF8Encoding(false)); } catch (Exception e) { Say("Protokoll: " + e.Message); }
        }
    }
    static void Act(Session me, string text, params object[] a) { Act(me.name, text, a); }
    static string BookPage(string who, int from)
    {
        const int N = 100; Line[] all; lock (book) all = book.ToArray(); var names = all.Select(x => x.who).Distinct().OrderBy(x => x).ToArray(); if (names.Contains(who)) all = all.Where(x => x.who == who).ToArray(); else who = ""; Array.Reverse(all); from = Math.Max(0, Math.Min(from, Math.Max(0, all.Length - 1)));
        var b = new StringBuilder("<section class=card><form method=get action='/protokoll' class=act><label for=wer>" + T("Zeigen") + "</label><select id=wer name=wer><option value=''>" + T("Alle") + string.Concat(names.Select(x => "<option value='" + H(x) + "'" + (x == who ? " selected" : "") + ">" + H(x))) + "</select><button class=quiet>" + T("Filtern") + "</button></form>");
        if (all.Length == 0) b.Append("<p class=dim>" + T("Noch keine Einträge.") + "</p>"); string day = null; foreach (var x in all.Skip(from).Take(N)) { string d = Day(x.at); if (d != day) { if (day != null) b.Append("</ul>"); b.Append("<h3>" + d + "</h3><ul class=book>"); day = d; } b.Append("<li><time>" + x.at.ToString("HH:mm") + "</time><b>" + H(x.who) + "</b><span>" + H(Words(x)) + "</span></li>"); } if (day != null) b.Append("</ul>");
        string q = "/protokoll?wer=" + Uri.EscapeDataString(who) + "&amp;ab="; if (all.Length > N) b.Append("<p class=pages>" + (from > 0 ? "<a href='" + q + Math.Max(0, from - N) + "'>" + T("Neuere") + "</a>" : "<span></span>") + "<span class=dim>" + T("{0} bis {1} von {2}", from + 1, Math.Min(all.Length, from + N), all.Length) + "</span>" + (from + N < all.Length ? "<a href='" + q + (from + N) + "'>" + T("Ältere") + "</a>" : "<span></span>") + "</p>");
        return b + "<p class=dim>" + T("Alles steht auch in der Datei Strikers-Protokoll.txt neben den Daten des Servers. Auf dieser Seite lässt sich nichts löschen.") + "</p></section>";
    }

    // ---- page: title, moderators, password of the admin
    static string SetPage(Session me)
    {
        string hid = "<input type=hidden name=form value='" + me.form + "'>"; var b = new StringBuilder(); lock (lk)
        {
            b.Append("<section class=card><h2>" + T("Titel der Seite") + "</h2><form method=post action='/einstellungen'>" + hid + "<input type=hidden name=was value=titel><label>" + T("Steht oben auf jeder Seite und im Browser-Tab") + "<input name=titel maxlength=40 required value='" + H(site) + "'></label><button>" + T("Speichern") + "</button></form></section>");
            b.Append("<section class=card><h2>" + T("Fußzeile") + "</h2><form method=post action='/einstellungen'>" + hid + "<input type=hidden name=was value=fuss><label>" + T("Freier Text unten auf jeder Seite, zum Beispiel Discord-Server oder Kontakt") + "<textarea name=fuss rows=4 maxlength=" + FootMax + ">" + H(foot) + "</textarea></label><p class=dim>" + T("Jeder Besucher sieht ihn. Internetadressen mit https:// und E-Mail-Adressen werden zu Links. Leer lassen, um die Fußzeile auszublenden.") + "</p><button>" + T("Speichern") + "</button></form></section>");
            b.Append(SheetCard(hid)); b.Append("<section class=card><h2>" + T("Moderatoren") + "</h2><p class=dim>" + T("Moderatoren melden sich mit ihrem eigenen Passwort an. Sie dürfen Lobbys und Turniere anlegen, ändern und löschen, Matches entscheiden und Spieler rauswerfen oder bannen. Cheat-Schutz, Protokoll und diese Einstellungen bleiben dir vorbehalten.") + "</p>");
            if (mods.Count == 0) b.Append("<p>" + T("Noch gibt es keine Moderatoren.") + "</p>"); else b.Append("<ul class=who>" + string.Concat(mods.OrderBy(m => m.name).Select(m => "<li><div><b>" + H(m.name) + "</b> <span class=dim>" + (m.last == default(DateTime) ? T("noch nie angemeldet") : T("zuletzt angemeldet {0}", Day(m.last.ToLocalTime(), true))) + "</span></div><form method=post action='/einstellungen' class=act>" + hid + "<input type=hidden name=id value='" + m.id + "'><select name=was aria-label='" + H(T("Aktion")) + Sep + "" + H(m.name) + "'><option value=''>" + T("Aktion") + " …<option value=neupass>" + T("Neues Passwort erzeugen") + "<option value=modweg>" + T("Moderator entfernen") + "</select><button class=quiet>OK</button></form></li>")) + "</ul>");
            b.Append("<form method=post action='/einstellungen'>" + hid + "<input type=hidden name=was value=mod><label>" + T("Name des neuen Moderators") + "<input name=name maxlength=24 required></label><button>" + T("Moderator anlegen") + "</button><p class=dim>" + T("Der Server erzeugt das Passwort und zeigt es einmal an.") + "</p></form></section>");
            b.Append("<section class=card><h2>" + T("Admin-Passwort") + "</h2>" + (Weak(password) ? "<p class=bad>" + T("Das jetzige Passwort ist schwach. Lass ein neues erzeugen.") + "</p>" : "") + (passwordFixed ? "<p class=dim>" + T("Es kommt aus der Umgebungsvariable STRIKERS_PASSWORD und lässt sich nur dort ändern.") + "</p>" : "<form method=post action='/einstellungen'>" + hid + "<input type=hidden name=was value=adminpass><label class=check><input type=checkbox name=sicher value=1 required> " + T("Neues Passwort erzeugen, das alte gilt sofort nicht mehr") + "</label><button class=red>" + T("Neues Admin-Passwort") + "</button></form><p class=dim>" + T("Es steht danach auch in der Datei Strikers-Passwort.txt.") + "</p>") + "</section>");
        }
        return b.ToString();
    }
    static string Shown(string who, string p) { return "<p>" + T("Passwort für {0}", "<b>" + H(who) + "</b>") + ":</p><p class=pass>" + H(p) + "</p><p>" + T("Es wird nur dieses eine Mal gezeigt.") + "</p>"; }
    const int FootMax = 500;
    // free text of the admin: everything is escaped, only addresses that begin with http(s):// and mail addresses become links
    static readonly System.Text.RegularExpressions.Regex Links = new System.Text.RegularExpressions.Regex(@"https?://[^\s<>""']+|(?<![\w.+-])[\w.+-]{1,64}@[\w-]+(?:\.[\w-]+)+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static string Foot()
    {
        string s; lock (lk) s = foot; return s == "" ? "" : "<footer>" + Plain(s, true) + "</footer>";
    }
    static string Fault(string s, params object[] a) { return "<p class=bad>" + T(s, a) + "</p>"; }
    static void SetPost(Func<string, string> v, Session me, string cookie)
    {
        string was = v("was"); int id; int.TryParse(v("id"), out id); lock (lk)
        {
            var m = mods.FirstOrDefault(x => x.id == id);
            if (was == "titel") { string t = One(v("titel"), 40).Trim(); if (t == "" || t.Length > 40) { me.flash = Fault("Der Titel braucht 1 bis 40 Zeichen."); return; } if (t != site) Act(me, "Titel der Seite: „{0}“ → „{1}“", site, t); site = t; dirty = true; me.flash = "<p>" + T("Der Titel ist gespeichert.") + "</p>"; }
            else if (was == "fuss") { string t = new string(v("fuss").Replace("\r\n", "\n").Replace('\r', '\n').Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim(); if (t.Length > FootMax) { me.flash = Fault("Die Fußzeile darf höchstens {0} Zeichen haben.", FootMax); return; } if (t != foot) { if (t == "") Act(me, "Fußzeile entfernt"); else Act(me, "Fußzeile geändert: „{0}“", One(t, 100)); } foot = t; dirty = true; me.flash = "<p>" + T("Die Fußzeile ist gespeichert.") + "</p>"; }
            else if (was == "seitehoch") SheetUp(id, me);
            else if (was == "mod")
            {
                string n = One(v("name"), 24).Trim(); if (n == "" || n.Length > 24) { me.flash = Fault("Der Name braucht 1 bis 24 Zeichen."); return; } if (n.Equals("Admin", StringComparison.OrdinalIgnoreCase) || n.Equals("Server", StringComparison.OrdinalIgnoreCase) || mods.Any(x => x.name.Equals(n, StringComparison.OrdinalIgnoreCase))) { me.flash = Fault("Diesen Namen gibt es schon."); return; } if (mods.Count >= 100) { me.flash = Fault("Mehr als 100 Moderatoren gehen nicht."); return; }
                m = new Mod { id = ++modIds, name = n, at = DateTime.UtcNow }; string p = Renew(m); mods.Add(m); Act(me, "Moderator „{0}“ angelegt", n); me.flash = Shown(n, p);
            }
            else if (was == "neupass" && m != null) { string p = Renew(m); EndSessions(m.id, null); Act(me, "Neues Passwort für Moderator „{0}“", m.name); me.flash = Shown(m.name, p); }
            else if (was == "modweg" && m != null) { mods.Remove(m); EndSessions(m.id, null); dirty = true; Act(me, "Moderator „{0}“ entfernt", m.name); me.flash = "<p>" + T("{0} ist kein Moderator mehr und wurde abgemeldet.", H(m.name)) + "</p>"; }
            else if (was == "adminpass" && v("sicher") == "1" && !passwordFixed) { SetPassword(); EndSessions(-1, cookie); Act(me, "Neues Admin-Passwort erzeugt"); me.flash = Shown("Admin", password); }
        }
    }

    // ---- file: "M" moderators, "W" title
    static void KeepStaff(List<string> o) { lock (lk) { foreach (var m in mods) o.Add(string.Join("\t", "M", m.id.ToString(), B64(m.name), m.salt, m.hash, m.at.Ticks.ToString(), m.last.Ticks.ToString())); o.Add("W\t" + B64(site) + "\t" + B64(foot)); } }
    static void LoadStaff(string[] a)
    {
        if (a[0] == "W" && a.Length >= 2) { site = UnB64(a[1]); if (site == "Strikers-Server") site = Brand; /* the title of new servers up to v37 */ if (a.Length > 2) foot = UnB64(a[2]); } else if (a[0] == "M" && a.Length == 7) { var m = new Mod { id = int.Parse(a[1]), name = UnB64(a[2]), salt = a[3], hash = a[4], at = new DateTime(long.Parse(a[5]), DateTimeKind.Utc), last = new DateTime(long.Parse(a[6]), DateTimeKind.Utc) }; mods.Add(m); modIds = Math.Max(modIds, m.id); }
    }
}
