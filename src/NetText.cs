// Languages of the pages. The German text in the program is the key, NetWords.cs has the others. What is written down for later (book,
// remarks, why a match was decided) is kept as a pattern with its values, so everybody reads it in their own language
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

static partial class NetServer
{
    static readonly string[] Tongues = { "de", "en", "fr", "es", "it" }, TongueNames = { "Deutsch", "English", "Français", "Español", "Italiano" };
    [ThreadStatic] static int lang;   // each request has a thread of its own; everywhere else 0, German
    static readonly Dictionary<string, string[]> words = Words5(); static readonly HashSet<string> missing = new HashSet<string>();
    static Dictionary<string, string[]> Words5() { var d = new Dictionary<string, string[]>(); var Texts = TextTable.Texts; for (int i = 0; i + 4 < Texts.Length; i += 5) d[Texts[i]] = Texts.Skip(i + 1).Take(4).ToArray(); return d; }
    // chosen on the page (cookie), else the first language of the browser that is known here, else English
    static int Tongue(string chosen, string browser)
    {
        int n = Array.IndexOf(Tongues, chosen); if (n >= 0) return n; if (browser.Length > 300) browser = browser.Substring(0, 300);
        foreach (string x in browser.Split(',').Select((s, i) => { var a = s.Split(';'); double q = 1; if (a.Length > 1) double.TryParse(a[1].Replace("q=", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out q); return new { s = a[0].Trim().ToLowerInvariant().Split('-')[0], q = q, i = i }; }).OrderByDescending(y => y.q).ThenBy(y => y.i).Select(y => y.s)) { n = Array.IndexOf(Tongues, x); if (n >= 0) return n; } return 1;
    }
    static string T(string de, params object[] a)
    {
        string s = de; string[] w; if (lang > 0) if (words.TryGetValue(de, out w)) s = w[lang - 1]; else if (logFile != null && de.Any(char.IsLetter)) lock (missing) if (missing.Add(de)) Log("text", "no translation: " + de);
        if (a == null || a.Length == 0) return s; try { return string.Format(CultureInfo.InvariantCulture, s, a); } catch (FormatException) { return s; }
    }
    static string Sep { get { return lang == 2 ? " : " : ": "; } }   // French has a space before the colon
    static string Day(DateTime d, bool time = false) { return d.ToString(lang == 0 ? time ? "dd.MM. HH:mm" : "dd.MM.yyyy" : lang == 1 ? time ? "d MMM HH:mm" : "d MMM yyyy" : time ? "dd/MM HH:mm" : "dd/MM/yyyy", CultureInfo.InvariantCulture); }

    // ---- pattern and values. A value may be one itself; the pattern "+" is a list
    class Msg { public string t; public object[] a; }
    static Msg Mk(string t, params object[] a) { return new Msg { t = t, a = a.Select(x => x is Msg ? x : Convert.ToString(x, CultureInfo.InvariantCulture)).ToArray() }; }
    static string Read(Msg m) { var a = m.a.Select(x => x is Msg ? Read((Msg)x) : x).ToArray(); return m.t == "+" ? string.Join("; ", a) : T(m.t.Replace("vor v33", "vor 1.0.0"), a); }   // the log may still have the words from before the release
    static string Esc(string s) { return s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)").Replace("|", "\\|"); }
    static string Pack(Msg m) { return "(" + Esc(m.t) + string.Concat(m.a.Select(x => "|" + (x is Msg ? Pack((Msg)x) : Esc((string)x)))) + ")"; }
    static object Unpack(string s, ref int i)
    {
        if (s[i] == '(') { i++; var p = new List<object>(); while (true) { p.Add(Unpack(s, ref i)); if (s[i++] == ')') break; } return new Msg { t = (string)p[0], a = p.Skip(1).ToArray() }; }
        var b = new StringBuilder(); while (s[i] != '|' && s[i] != ')') { if (s[i] == '\\') i++; b.Append(s[i++]); } return b.ToString();
    }
}
