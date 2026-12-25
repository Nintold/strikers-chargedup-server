using System; using System.Collections.Generic; using System.Linq; using System.Text;
// pages of the admin in the menu: a link to somewhere else, or a text in simple Markdown (rules for example). The text is turned into HTML once,
// when it is saved or loaded. Everything in it is escaped first; tags come only from here, addresses only http(s), mailto and pages of this server
static partial class NetServer
{
    class Sheet { public int id; public string name = "", url = "", text = "", html = ""; public bool Out { get { return url != ""; } } }
    static readonly List<Sheet> sheets = new List<Sheet>(); static int sheetIds;   // under lk, in the order of the menu
    const int MaxSheets = 12, SheetName = 24, SheetText = 10000, SheetUrl = 500, SheetPost_ = 100000;   // the last: bytes of a request, a letter can take nine
    const string Away = " rel='noopener noreferrer nofollow'";

    // ---- menu, page, settings
    static string SheetNav(string tab) { lock (lk) return string.Concat(sheets.Select(x => x.Out ? "<a href='" + H(x.url) + "' target=_blank" + Away + " title='" + H(T("Öffnet in einem neuen Tab")) + "'>" + H(x.name) + " ↗</a>" : "<a href='/seite/" + x.id + "'" + (tab == "s" + x.id ? " aria-current=page" : "") + ">" + H(x.name) + "</a>")); }
    static string SheetPage(int id, Session me)
    {
        Sheet x; lock (lk) x = sheets.FirstOrDefault(y => y.id == id && !y.Out); if (x == null) return null;
        return Page(x.name, "<section class='card text'>" + x.html + "</section>", me, 0, "s" + id, 0, me != null && me.Master ? "<a class=btn href='/einstellungen/seite/" + id + "'>" + T("Bearbeiten") + "</a>" : "");
    }
    static string SheetCard(string hid)
    {
        var b = new StringBuilder("<section class=card><h2>" + T("Eigene Seiten") + "</h2><p class=dim>" + T("Sie stehen für jeden Besucher in der Navigation: Textseiten, zum Beispiel mit Regeln, oder Links zu anderen Webseiten.") + "</p>"); if (sheets.Count > 0) b.Append("<ul class=who>"); int n = 0;
        foreach (var x in sheets) b.Append("<li><div><a href='/einstellungen/seite/" + x.id + "'><b>" + H(x.name) + "</b></a> <span class=dim>" + (x.Out ? H(x.url) : T("Textseite")) + "</span></div>" + (n++ == 0 ? "" : "<form method=post action='/einstellungen' class=act>" + hid + "<input type=hidden name=was value=seitehoch><input type=hidden name=id value=" + x.id + "><button class=quiet aria-label='" + H(T("{0} nach vorn", x.name)) + "'>" + T("Nach vorn") + "</button></form>") + "</li>");
        if (sheets.Count > 0) b.Append("</ul>"); return b + (sheets.Count >= MaxSheets ? "<p class=dim>" + T("Mehr als {0} Seiten gehen nicht.", MaxSheets) + "</p>" : "<p><a class=btn href='/einstellungen/seite/neu'>" + T("Neue Textseite") + "</a><a class=btn href='/einstellungen/link/neu'>" + T("Neuer Link") + "</a></p>") + "</section>";
    }
    static string SheetForm(string path, Session me)
    {
        string k = path.Substring(path.LastIndexOf('/') + 1); if (k == "neu") return SheetForm(0, path.Contains("/link/"), "", "", "", me); int id; if (!int.TryParse(k, out id)) return null;
        Sheet x; lock (lk) x = sheets.FirstOrDefault(y => y.id == id); return x == null ? null : SheetForm(id, x.Out, x.name, x.url, x.text, me);
    }
    static string SheetForm(int id, bool link, string name, string url, string text, Session me, string bad = "")
    {
        string hid = "<input type=hidden name=form value='" + me.form + "'><input type=hidden name=id value=" + id + ">", b = "<form class=card method=post action='/einstellungen/seite'>" + hid + "<input type=hidden name=art value=" + (link ? "link" : "text") + ">" + bad + "<label>" + T("Name in der Navigation") + "<input name=name maxlength=" + SheetName + " required value='" + H(name) + "'></label>";
        if (link) b += "<label>" + T("Adresse, zum Beispiel https://discord.gg/…") + "<input name=url inputmode=url maxlength=" + SheetUrl + " required value='" + H(url) + "'></label>";
        else b += "<label>" + T("Text") + "<textarea name=text rows=18 maxlength=" + SheetText + " required>\n" + H(text) + "</textarea></label><p class=dim>" + T("Der Text darf Markdown enthalten:") + "</p><pre><code># " + T("Überschrift") + "\n**" + T("fett") + "** *" + T("kursiv") + "*\n- " + T("Liste") + "\n1. " + T("Liste mit Nummern") + "\n[" + T("Text") + "](https://example.org)</code></pre><p class=dim>" + T("Auch Zitate mit >, Tabellen mit | und Linien mit --- gehen. HTML wird nicht ausgeführt, Bilder erscheinen als Link.") + "</p>";
        b += "<button>" + T("Speichern") + "</button></form>"; if (id != 0) b += "<form class=card method=post action='/einstellungen/seite'>" + hid + "<input type=hidden name=art value=weg><h2>" + T("Seite löschen") + "</h2><label class=check><input type=checkbox name=sicher value=1 required> " + T("Ja, die Seite mit ihrem Inhalt löschen") + "</label><button>" + T("Löschen") + "</button></form>";
        return Page(id == 0 ? link ? T("Neuer Link") : T("Neue Textseite") : name, b, me, 0, "einstellungen", up: "<a href='/einstellungen'>← " + T("Einstellungen") + "</a>");
    }
    // saves; null and "go", or the form again with what was typed and what is wrong with it
    static string SheetPost(Func<string, string> v, Session me, out string go)
    {
        go = "/einstellungen"; int id; int.TryParse(v("id"), out id); bool link = v("art") == "link"; lock (lk)
        {
            var x = sheets.FirstOrDefault(y => y.id == id); if (id != 0 && x == null) { me.flash = Fault("Diese Seite gibt es nicht mehr."); return null; }
            if (v("art") == "weg") { if (x != null && v("sicher") == "1") { sheets.Remove(x); dirty = true; Act(me, "Seite „{0}“ gelöscht", x.name); me.flash = "<p>" + T("„{0}“ ist gelöscht.", H(x.name)) + "</p>"; } return null; }
            string name = One(v("name"), 1000).Trim(), url = v("url"), text = Clean(v("text")), bad = ""; if (link && url != "" && !url.Contains("://")) url = "https://" + url;
            if (x != null) link = x.Out;
            if (name == "" || name.Length > SheetName) bad = Fault("Der Name braucht 1 bis 24 Zeichen."); else if (sheets.Any(y => y != x && y.name.Equals(name, StringComparison.OrdinalIgnoreCase))) bad = Fault("Diesen Namen gibt es schon."); else if (x == null && sheets.Count >= MaxSheets) bad = Fault("Mehr als {0} Seiten gehen nicht.", MaxSheets);
            else if (link && (url.Length > SheetUrl || !WebUrl(url))) bad = Fault("Die Adresse muss mit https:// oder http:// beginnen und darf keine Leerzeichen haben."); else if (!link && (text == "" || text.Length > SheetText)) bad = Fault("Der Text braucht 1 bis {0} Zeichen.", SheetText);
            if (bad != "") return SheetForm(id, link, name, url, text, me, bad);
            if (x == null) { sheets.Add(x = new Sheet { id = ++sheetIds }); Act(me, "Seite „{0}“ angelegt", name); } else if (x.name != name || x.url != (link ? url : "") || x.text != (link ? "" : text)) Act(me, "Seite „{0}“ geändert", name);
            x.name = name; x.url = link ? url : ""; x.text = link ? "" : text; x.html = Markdown(x.text); dirty = true; me.flash = "<p>" + T("Gespeichert.") + "</p>"; if (!link) go = "/seite/" + x.id; return null;
        }
    }
    static void SheetUp(int id, Session me) { int i = sheets.FindIndex(y => y.id == id); if (i < 1) return; var x = sheets[i]; sheets.RemoveAt(i); sheets.Insert(i - 1, x); dirty = true; Act(me, "Seite „{0}“ nach vorn verschoben", x.name); }

    // ---- file: "Y" number, name, address, text; the order is the one of the menu
    static void KeepSheets(List<string> o) { lock (lk) foreach (var x in sheets) o.Add(string.Join("\t", "Y", x.id.ToString(), B64(x.name), B64(x.url), B64(x.text))); }
    static void LoadSheet(string[] a) { if (a.Length != 5) return; var x = new Sheet { id = int.Parse(a[1]), name = UnB64(a[2]), url = UnB64(a[3]), text = UnB64(a[4]) }; if (x.url != "" && !WebUrl(x.url)) return; x.html = Markdown(x.text); sheets.Add(x); sheetIds = Math.Max(sheetIds, x.id); }

    // ---- Markdown
    static string Clean(string s) { return new string(s.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim('\n', ' '); }
    static bool WebUrl(string u) { Uri x; return (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) && !u.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) && Uri.TryCreate(u, UriKind.Absolute, out x) && x.Host != "" && x.UserInfo == ""; }
    static string LinkTo(string u, string html) { bool web = WebUrl(u); if (!web && !u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(u, @"\A/([a-z0-9][a-z0-9/-]*)?\z")) return null; return "<a href='" + H(u) + "'" + (web ? Away : "") + ">" + html + "</a>"; }
    // plain text: escaped, addresses in it become links
    static string Plain(string s, bool links)
    {
        var b = new StringBuilder(); int at = 0; if (links) foreach (System.Text.RegularExpressions.Match m in Links.Matches(s)) { string u = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')'), to = LinkTo(u.Contains("://") ? u : "mailto:" + u, H(u)); if (to == null) continue; b.Append(H(s.Substring(at, m.Index - at)) + to); at = m.Index + u.Length; }
        return (b + H(s.Substring(at))).Replace("\n", "<br>");
    }
    static string Markdown(string s) { return s == "" ? "" : Blocks(s.Split('\n').ToList(), 0); }
    const int Deepest = 5;
    static int Dent(string s) { int n = 0; while (n < s.Length && s[n] == ' ') n++; return n; }
    // "- text", "1. text": number of letters before the text, 0 = no list. num: -1 without numbers
    static int Item(string s, out int num)
    {
        num = -1; int d = Dent(s), i = d; if (i >= s.Length) return 0; if ("-*+".IndexOf(s[i]) >= 0) i++; else { while (i < s.Length && i - d < 6 && s[i] >= '0' && s[i] <= '9') i++; if (i == d || i >= s.Length || s[i] != '.' && s[i] != ')') return 0; num = int.Parse(s.Substring(d, i - d)); i++; }
        return i < s.Length && s[i] == ' ' && s.Substring(i).Trim() != "" ? i + 1 : 0;
    }
    static bool Rule(string s) { s = s.Replace(" ", ""); return s.Length >= 3 && "-*_".IndexOf(s[0]) >= 0 && s.All(c => c == s[0]); }
    static int Head(string s) { int d = Dent(s), n = 0; while (d + n < s.Length && s[d + n] == '#') n++; return d < 4 && n > 0 && n < 7 && d + n < s.Length && s[d + n] == ' ' && s.Substring(d + n).Trim(' ', '#') != "" ? n : 0; }
    static bool Fence(string s) { return s.TrimStart().StartsWith("```", StringComparison.Ordinal); }
    static bool Table(List<string> l, int i) { return i + 1 < l.Count && l[i].Contains("|") && l[i + 1].Contains("|") && l[i + 1].Contains("-") && l[i + 1].All(c => " |:-".IndexOf(c) >= 0); }
    static string[] Cells(string s) { s = s.Trim(); if (s.StartsWith("|", StringComparison.Ordinal)) s = s.Substring(1); if (s.EndsWith("|", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 1); return s.Split('|').Select(x => x.Trim()).ToArray(); }
    static bool Starts(List<string> l, int i, int deep) { int n; string s = l[i]; return s.Trim() == "" || Head(s) > 0 || Rule(s) || Fence(s) || Table(l, i) || deep < Deepest && (s.TrimStart().StartsWith(">", StringComparison.Ordinal) || Item(s, out n) > 0); }
    static string Blocks(List<string> l, int deep)
    {
        var b = new StringBuilder(); int i = 0, num; while (i < l.Count)
        {
            string s = l[i]; int n; if (s.Trim() == "") { i++; continue; }
            if (Fence(s)) { var c = new List<string>(); for (i++; i < l.Count && !Fence(l[i]); i++) c.Add(l[i]); i++; b.Append("<pre><code>" + H(string.Join("\n", c)) + "</code></pre>"); }
            else if ((n = Head(s)) > 0) { n = Math.Min(n + 1, 6); b.Append("<h" + n + ">" + Inline(s.Trim().Trim('#').Trim(), 0, true) + "</h" + n + ">"); i++; }
            else if (Rule(s)) { b.Append("<hr>"); i++; }
            else if (Table(l, i))
            {
                var h = Cells(s); b.Append("<div class=wide><table><tr>" + string.Concat(h.Select(x => "<th>" + Inline(x, 0, true))) + "</tr>"); for (i += 2; i < l.Count && l[i].Contains("|"); i++) { var c = Cells(l[i]); b.Append("<tr>" + string.Concat(h.Select((x, k) => "<td>" + (k < c.Length ? Inline(c[k], 0, true) : ""))) + "</tr>"); }
                b.Append("</table></div>");
            }
            else if (deep < Deepest && s.TrimStart().StartsWith(">", StringComparison.Ordinal)) { var c = new List<string>(); for (; i < l.Count && l[i].TrimStart().StartsWith(">", StringComparison.Ordinal); i++) { string x = l[i].TrimStart().Substring(1); c.Add(x.StartsWith(" ", StringComparison.Ordinal) ? x.Substring(1) : x); } b.Append("<blockquote>" + Blocks(c, deep + 1) + "</blockquote>"); }
            else if (deep < Deepest && Item(s, out num) > 0)
            {
                int left = Dent(s), k, start = num; bool counts = num >= 0; List<string> c = null; b.Append(counts ? start == 1 ? "<ol>" : "<ol start=" + start + ">" : "<ul>"); Action end = () => { if (c == null) return; string h = Blocks(c, deep + 1); if (h.StartsWith("<p>", StringComparison.Ordinal)) { int e = h.IndexOf("</p>", StringComparison.Ordinal); h = h.Substring(3, e - 3) + h.Substring(e + 4); } b.Append("<li>" + h + "</li>"); };
                while (i < l.Count)
                {
                    s = l[i]; int d = Dent(s); n = Item(s, out k);
                    if (s.Trim() == "") { int j = i; while (j < l.Count && l[j].Trim() == "") j++; if (j >= l.Count || Dent(l[j]) < left + 2 && !(Item(l[j], out k) > 0 && k >= 0 == counts && !Rule(l[j]))) break; c.Add(""); i = j; }
                    else if (d < left + 2 && n > 0 && k >= 0 == counts && !Rule(s)) { end(); c = new List<string> { s.Substring(n).TrimStart() }; i++; }
                    else if (d >= left + 2) { c.Add(s.Substring(Math.Min(d, left + (counts ? 3 : 2)))); i++; }
                    else if (Starts(l, i, deep) || c[c.Count - 1] == "") break; else { c.Add(s); i++; }
                }
                end(); b.Append(counts ? "</ol>" : "</ul>");
            }
            else { var c = new List<string> { s.Trim() }; for (i++; i < l.Count && !Starts(l, i, deep); i++) c.Add(l[i].Trim()); b.Append("<p>" + Inline(string.Join("\n", c), 0, true) + "</p>"); }
        }
        return b.ToString();
    }
    static bool Wordy(string s, int i) { return i >= 0 && i < s.Length && char.IsLetterOrDigit(s[i]); }
    static string Inline(string s, int deep, bool links)
    {
        var b = new StringBuilder(); var t = new StringBuilder(); int i = 0; Action<string, int> put = (h, to) => { b.Append(Plain(t.ToString(), links)); t.Length = 0; b.Append(h); i = to; }; if (deep > Deepest) return Plain(s, links);
        while (i < s.Length)
        {
            char c = s[i]; if (c == '\\' && i + 1 < s.Length && (char.IsPunctuation(s[i + 1]) || char.IsSymbol(s[i + 1]))) { put(H(s.Substring(i + 1, 1)), i + 2); continue; }
            if (c == '`') { int e = s.IndexOf('`', i + 1); if (e > i + 1) { put("<code>" + H(s.Substring(i + 1, e - i - 1)) + "</code>", e + 1); continue; } }
            if (links && (c == 'h' || c == 'H') && !Wordy(s, i - 1) && (string.CompareOrdinal(s, i, "http", 0, 4) == 0 || c == 'H')) { var m = Links.Match(s, i); if (m.Success && m.Index == i && m.Value.Contains("://")) { string u = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '*', '_', '~'), h = LinkTo(u, H(u)); if (h != null) { put(h, i + u.Length); continue; } } }
            if (c == '[' || c == '!' && i + 1 < s.Length && s[i + 1] == '[')
            {
                int o = c == '!' ? i + 1 : i, d = 0, e = o; for (; e < s.Length; e++) if (s[e] == '\\') e++; else if (s[e] == '[') d++; else if (s[e] == ']' && --d == 0) break;
                if (e + 1 < s.Length && s[e + 1] == '(') { int f = e + 1; d = 0; for (; f < s.Length && s[f] != '\n'; f++) if (s[f] == '(') d++; else if (s[f] == ')' && --d == 0) break; if (f < s.Length && s[f] == ')') { string u = s.Substring(e + 2, f - e - 2).Trim().Split(' ')[0].Trim('<', '>'), x = s.Substring(o + 1, e - o - 1), h = Inline(x == "" ? u : x, deep + 1, false); if (links) h = LinkTo(u, h); if (h != null) { put(h, f + 1); continue; } } }
            }
            if ((c == '*' || c == '_' || c == '~') && i + 2 < s.Length && (c != '_' || !Wordy(s, i - 1)))
            {
                bool two = s[i + 1] == c; int n = two ? 2 : 1, e = i + n; string mark = new string(c, n); if ((two || c != '~') && !char.IsWhiteSpace(s[i + n]) && s[i + n] != c)
                {
                    while ((e = s.IndexOf(mark, e + 1 > s.Length ? s.Length : e + 1, StringComparison.Ordinal)) > 0) { if (two) { if (c == '*' && e + 2 < s.Length && s[e + 2] == '*') e++; } else if (e + 1 < s.Length && s[e + 1] == c) { e++; continue; } if (!char.IsWhiteSpace(s[e - 1]) && (c != '_' || !Wordy(s, e + n))) break; }
                    if (e > 0) { string g = c == '~' ? "s" : two ? "strong" : "em"; put("<" + g + ">" + Inline(s.Substring(i + n, e - i - n), deep + 1, links) + "</" + g + ">", e + n); continue; }
                }
                else if (s[i + n] == c && two) { int e3 = s.IndexOf(new string(c, 3), i + 3, StringComparison.Ordinal); if (c != '~' && e3 > i + 3) { put("<strong><em>" + Inline(s.Substring(i + 3, e3 - i - 3), deep + 1, links) + "</em></strong>", e3 + 3); continue; } }
                while (i < s.Length && s[i] == c) { t.Append(c); i++; } continue;
            }
            t.Append(c); i++;
        }
        put("", i); return b.ToString();
    }
    const string SheetCss = ".text{overflow-wrap:anywhere}.text>:first-child{margin-top:0}.text h2{font-size:1.3rem;margin:1.4em 0 .5em}.text h3{font-size:1.1rem}.text h4,.text h5,.text h6{margin:1.2em 0 .3em}.text ul,.text ol{margin:.6em 0;padding-left:1.6em}.text li{margin:.25em 0}.text li>ul,.text li>ol{margin:.25em 0}blockquote{margin:.8em 0;padding:2px 14px;border-left:4px solid var(--line);color:var(--dim)}hr{border:0;border-top:1px solid var(--line);margin:1.4em 0}code{font:.9em ui-monospace,monospace;background:var(--in);border-radius:4px;padding:1px 5px}pre{background:var(--in);border:1px solid var(--line);border-radius:8px;padding:10px 12px;overflow-x:auto}pre code{background:none;padding:0}.card>p>.btn{margin-bottom:8px}.menu a{overflow-wrap:anywhere}";
}