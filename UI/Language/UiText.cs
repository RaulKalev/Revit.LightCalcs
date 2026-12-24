using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LightCalcs.UI.Language
{
    /// <summary>The languages of the window. The report has its own (<see cref="Report.ReportLanguage"/>).</summary>
    public enum UiLanguage { English, Estonian }

    /// <summary>
    /// The window's texts in the chosen language. The code, the engine and the automation API speak English; a text is translated
    /// only where the window shows it, so logs, stored data and the API stay the same in every language. A text is found
    /// whole, by a pattern with {0} for what changes in it (<see cref="EstonianTexts"/>), or sentence by sentence; one that is not
    /// found is shown in English.
    /// </summary>
    public static class UiText
    {
        private const int CacheSize = 2000, DeepestPart = 6;

        private static UiLanguage _language;
        private static readonly ConcurrentDictionary<string, string> Cache = new ConcurrentDictionary<string, string>();

        /// <summary>The window's language; set before a window is made.</summary>
        public static UiLanguage Language
        {
            get => _language;
            set { _language = value; Cache.Clear(); }
        }

        /// <summary>As stored in the user's preferences.</summary>
        public static string Code(UiLanguage language) => language == UiLanguage.Estonian ? "et" : "en";

        public static UiLanguage FromCode(string code) => string.Equals(code, "et", StringComparison.OrdinalIgnoreCase) ? UiLanguage.Estonian : UiLanguage.English;

        /// <summary>The report's words in the window's language, for results the window shows with them.</summary>
        public static Report.ReportText ReportWords => new Report.ReportText(_language == UiLanguage.Estonian ? Report.ReportLanguage.Estonian : Report.ReportLanguage.English);

        /// <summary><paramref name="text"/> in the window's language.</summary>
        public static string T(string text)
        {
            if (_language == UiLanguage.English || string.IsNullOrWhiteSpace(text)) return text;
            if (Cache.TryGetValue(text, out string known)) return known;
            string found = Find(text, 0) ?? text;
            if (Cache.Count >= CacheSize) Cache.Clear();
            Cache[text] = found;
            return found;
        }

        /// <summary>A text with places for values, such as "Go to {0}"; the values are translated too.</summary>
        public static string T(string pattern, params object[] values) =>
            string.Format(CultureInfo.CurrentCulture, T(pattern), values.Select(v => v is string s ? T(s) : v).ToArray());

        /// <summary>
        /// A warning of a run: "EL : V1D: The file has 57 lamp sets; …" keeps the name in front of it and translates what is said about it.
        /// Translated one by one, because a warning can hold the "; " that stands between them.
        /// </summary>
        public static string Warning(string text)
        {
            if (_language == UiLanguage.English || string.IsNullOrWhiteSpace(text)) return text;
            for (int i = text.LastIndexOf(": ", StringComparison.Ordinal); i > 0; i = text.LastIndexOf(": ", i - 1, StringComparison.Ordinal))
            {
                string said = text.Substring(i + 2), translated = T(said);
                if (translated != said) return text.Substring(0, i + 2) + translated;
            }
            return T(text);
        }

        // ------------------------------------------------------------------ finding

        private sealed class Pattern
        {
            public string Translation, Start, End, Longest;
            public int Letters;
            public bool OnlyInside, ManySentences;
            public Regex Regex;
            /// <summary>The places the translation leaves out: only a plural's ending may stand there.</summary>
            public List<string> LeftOut;
            /// <summary>The places between quotation marks hold names the user gave, which are never translated.</summary>
            public HashSet<string> Names;
        }

        // So common that they are looked for only inside another text
        private static readonly HashSet<string> OnlyInside = new HashSet<string> { "{0} or {1}", "and {0}", "by {0}" };

        private static readonly Regex Place = new Regex(@"\{(\d+)\}", RegexOptions.CultureInvariant);

        // The room types and the defaults of the energy have their Estonian names with them
        private static readonly Lazy<Dictionary<string, string>> RoomNames = new Lazy<Dictionary<string, string>>(() =>
            Domain.RoomProfiles.All.SelectMany(r => new[] { (r.Name, r.NameEt), (r.Label, r.Text(true)) })
                .Concat(Domain.ExteriorProfiles.All.SelectMany(r => new[] { (r.Name, r.NameEt), (r.Label, r.Text(true)) }))
                .Concat(Domain.EnergyDefaults.BuildingHours.Concat(Domain.EnergyDefaults.Absences).Select(d => (d.Name, d.NameEt)))
                .Concat(((Domain.PresenceControl[])Enum.GetValues(typeof(Domain.PresenceControl))).Select(c =>
                    (new Report.ReportText(Report.ReportLanguage.English).PresenceName(c), new Report.ReportText(Report.ReportLanguage.Estonian).PresenceName(c)))).GroupBy(r => r.Item1).ToDictionary(g => g.Key, g => g.First().Item2));

        // The most telling pattern first: "{0} luminaire{1} placed" before "{0} luminaire{1}"
        private static readonly Lazy<List<Pattern>> Patterns = new Lazy<List<Pattern>>(() =>
            EstonianTexts.All.Where(e => Place.IsMatch(e.Key)).Select(e => Read(e.Key, e.Value)).OrderByDescending(p => p.Letters).ToList());

        private static IEnumerable<string> Places(string text) => Place.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value);

        // "s", " is", "s are": nothing the user would miss
        private static bool IsEnding(string value) => value.Length <= 6 && value.All(c => char.IsLetter(c) || c == ' ');

        private static Pattern Read(string key, string translation)
        {
            string[] fixedParts = Regex.Split(key, @"\{\d+\}");
            string regex = string.Concat(Regex.Split(key, @"(\{\d+\})").Select(p =>
                Place.Match(p) is Match m && m.Success ? $"(?<p{m.Groups[1].Value}>.*?)" : Regex.Escape(p)));
            return new Pattern
            {
                Translation = translation, Start = fixedParts.First(), End = fixedParts.Last(), Longest = fixedParts.OrderByDescending(p => p.Length).First(),
                Letters = fixedParts.Sum(p => p.Length), OnlyInside = OnlyInside.Contains(key), ManySentences = key.Contains(". "),
                Regex = new Regex("^" + regex + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline),
                LeftOut = Places(key).Except(Places(translation)).ToList(),
                Names = new HashSet<string>(Regex.Matches(key, @"'\{(\d+)\}'").Cast<Match>().Select(m => m.Groups[1].Value))
            };
        }

        /// <summary>The translation, or null when nothing of the text is known.</summary>
        private static string Find(string text, int depth)
        {
            string core = text.Trim();
            if (core.Length == 0 || depth > DeepestPart || !core.Any(char.IsLetter)) return null;
            string found = FindCore(core, depth);
            if (found == null) return null;
            int before = text.IndexOf(core, StringComparison.Ordinal);
            return text.Substring(0, before) + found + text.Substring(before + core.Length);
        }

        private static string FindCore(string text, int depth)
        {
            if (EstonianTexts.All.TryGetValue(text, out string whole) || RoomNames.Value.TryGetValue(text, out whole)) return whole;
            if (text.IndexOf('\n') >= 0) return InParts(text, "\n", depth);
            return ByPattern(text, depth, true) ?? InSentences(text, depth) ?? ByPattern(text, depth) ?? InParts(text, ". ", depth) ?? InParts(text, "; ", depth) ?? InParts(text, ", ", depth);
        }

        /// <summary>
        /// A text of several sentences where each of them is known, alone or as a text of two or more. Looked for before the patterns of
        /// one sentence, whose places would take in the sentences that follow. Null when a sentence is not known.
        /// </summary>
        private static string InSentences(string text, int depth)
        {
            string[] parts = text.Split(new[] { ". " }, StringSplitOptions.None);
            if (parts.Length < 2 || depth >= DeepestPart) return null;
            var rest = new string[parts.Length + 1];      // the translation from each sentence to the end
            rest[parts.Length] = "";
            for (int from = parts.Length - 1; from >= 0; from--)
                for (int next = from + 1; next <= parts.Length && rest[from] == null; next++)
                {
                    if (rest[next] == null || from == 0 && next == parts.Length) continue;
                    string some = string.Join(". ", parts.Skip(from).Take(next - from)) + (next < parts.Length ? "." : "");
                    if (!EstonianTexts.All.TryGetValue(some, out string known)) known = ByPattern(some, depth + 1, sentence: true);
                    if (known != null) rest[from] = known + (next < parts.Length ? " " + rest[next] : "");
                }
            return rest[0];
        }

        /// <param name="sentence">The text stands alone as a sentence, so patterns that belong inside another text do not count.</param>
        private static string ByPattern(string text, int depth, bool manySentences = false, bool sentence = false)
        {
            foreach (Pattern p in Patterns.Value)
            {
                if (manySentences && !p.ManySentences || p.OnlyInside && (depth == 0 || sentence) || text.IndexOf(p.Longest, StringComparison.Ordinal) < 0 ||
                    !text.StartsWith(p.Start, StringComparison.Ordinal) || !text.EndsWith(p.End, StringComparison.Ordinal)) continue;
                Match m = p.Regex.Match(text);
                if (!m.Success || !p.LeftOut.All(n => IsEnding(m.Groups["p" + n].Value))) continue;
                string filled = Place.Replace(p.Translation, place =>
                {
                    string number = place.Groups[1].Value, value = m.Groups["p" + number].Value;
                    return p.Names.Contains(number) ? value : Find(value, depth + 1) ?? value;
                });
                return One(filled);
            }
            return null;
        }

        /// <summary>The text part by part; null when it has one part only or none of them is known.</summary>
        private static string InParts(string text, string separator, int depth)
        {
            string[] parts = text.Split(new[] { separator }, StringSplitOptions.None);
            if (parts.Length < 2) return null;
            bool any = false;
            for (int i = 0; i < parts.Length; i++)
            {
                string found = null;
                if (separator == ". " && i < parts.Length - 1 && Find(parts[i] + ".", depth + 1) is string sentence && sentence.EndsWith(".", StringComparison.Ordinal))
                    found = sentence.Substring(0, sentence.Length - 1);
                found = found ?? Find(parts[i], depth + 1);
                if (found == null) continue;
                parts[i] = found;
                any = true;
            }
            return any ? string.Join(separator, parts) : null;
        }

        // Estonian counts "1 valgusti" but "2 valgustit"
        private static readonly Dictionary<string, string> Single = new Dictionary<string, string>
        {
            ["valgustit"] = "valgusti", ["ruumi"] = "ruum", ["tsooni"] = "tsoon", ["kohta"] = "koht", ["lõiku"] = "lõik", ["punkti"] = "punkt",
            ["arvutuspunkti"] = "arvutuspunkt", ["hoiatust"] = "hoiatus", ["paigutust"] = "paigutus", ["arvutust"] = "arvutus", ["seina"] = "sein",
            ["seinatüüpi"] = "seinatüüp", ["posti"] = "post", ["joont"] = "joon", ["pööret"] = "pööre"
        };

        private static readonly Regex OneOf = new Regex(@"(?<![\d.,])1 (\w+)", RegexOptions.CultureInvariant);

        private static string One(string text) =>
            OneOf.Replace(text, m => Single.TryGetValue(m.Groups[1].Value, out string one) ? "1 " + one : m.Value);
    }
}
