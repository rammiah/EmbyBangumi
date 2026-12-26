using System.Text.RegularExpressions;
using static EmbyBangumi.Store;

namespace EmbyBangumi;

public sealed partial class Client
{
    static readonly Regex JapaneseDot = new(@"\s*[・･·‧]\s*");
    static readonly Regex ChineseDot = new(@"\s*[·・‧•]\s*");
    static readonly Regex ChineseDotSpaces = new(@"\s*([·・‧•])\s*");
    static readonly char[] AliasSeparators = ['、', '，', ',', '/', '／'];
    static readonly HashSet<string> IgnoredAliasKeys = new(StringComparer.OrdinalIgnoreCase) { "kana", "romaji", "en", "eng" };
    static readonly HashSet<string> ChineseAliasKeys = new(StringComparer.OrdinalIgnoreCase) { "zh", "cn", "中文", "中文名" };
    static readonly HashSet<string> JapaneseAliasKeys = new(StringComparer.OrdinalIgnoreCase) { "jp", "ja", "日文", "日文名", "原名", "自称" };

    static bool BangumiCover(Uri uri) => uri.Host == "lain.bgm.tv" &&
        uri.AbsolutePath.StartsWith("/pic/cover/l/", StringComparison.Ordinal);

    static readonly string BangumiAgent = $"rammiah/EmbyBangumi/{typeof(Client).Assembly.GetName().Version}";

    static bool IsJapaneseName(string name) => !string.IsNullOrEmpty(name) &&
        (ChineseIdeograph.IsMatch(name) || name.Any(c => c is >= 'ぁ' and <= 'ヿ' or >= 'ｦ' and <= 'ﾟ'));
    static string CleanJapaneseName(string name) => JapaneseDot.Replace(name?.Trim() ?? "", "・");
    static string CleanChineseName(string name) => ChineseDotSpaces.Replace(name?.Trim() ?? "", "$1");
    static string CompactName(string value) => new((value ?? "").Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c) && c is not ('・' or '･' or '·' or '‧' or '•')).ToArray());
    static bool IsHiraganaReading(string value) => !string.IsNullOrEmpty(value) &&
        value.All(c => c is (>= 'ぁ' and <= 'ゖ') or 'ー' || char.IsWhiteSpace(c));

    static IEnumerable<(string key, string value)> RawBangumiAliases(JObject character)
    {
        if (character["info"] is not JObject info || info["alias"] is not JToken alias) yield break;
        if (alias.Type == JTokenType.String)
        {
            yield return ("", (string)alias);
            yield break;
        }
        if (alias is JArray list)
        {
            foreach (var item in list)
            {
                if (item is JObject obj) yield return ((string)obj["key"] ?? "", (string)obj["value"] ?? "");
                else if (item.Type == JTokenType.String) yield return ("", (string)item);
            }
            yield break;
        }
        if (alias is JObject map)
        {
            foreach (var prop in map.Properties())
                if (prop.Value.Type == JTokenType.String) yield return (prop.Name, (string)prop.Value);
        }
    }

    static JObject BangumiAliases(JObject character, string name, string nameCn)
    {
        var compact = CompactName(name);
        var hasKanji = ChineseIdeograph.IsMatch(name);
        var ja = new List<string>();
        var zh = new List<string>();
        foreach (var (rawKey, rawValue) in RawBangumiAliases(character))
        {
            var key = rawKey.Trim();
            if (IgnoredAliasKeys.Contains(key) || string.IsNullOrWhiteSpace(rawValue)) continue;
            foreach (var piece in rawValue.Split(AliasSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                var value = piece.Trim();
                if (value.Length == 0 || value == nameCn || CompactName(value) == compact) continue;
                if (ChineseAliasKeys.Contains(key))
                {
                    var cleaned = CleanChineseName(value);
                    if (IsChinese(cleaned) && cleaned != nameCn && !zh.Contains(cleaned)) zh.Add(cleaned);
                }
                else if (JapaneseAliasKeys.Contains(key))
                {
                    if (hasKanji && (key.Equals("jp", StringComparison.OrdinalIgnoreCase) || key.Equals("ja", StringComparison.OrdinalIgnoreCase)) && IsHiraganaReading(value)) continue;
                    var cleaned = CleanJapaneseName(value);
                    if (IsJapaneseName(cleaned) && CompactName(cleaned) != compact && !ja.Contains(cleaned)) ja.Add(cleaned);
                }
                else if (IsChinese(value))
                {
                    var cleaned = CleanChineseName(value);
                    if (cleaned != nameCn && !zh.Contains(cleaned)) zh.Add(cleaned);
                }
                else if (IsJapaneseName(value))
                {
                    var cleaned = CleanJapaneseName(value);
                    if (CompactName(cleaned) != compact && !ja.Contains(cleaned)) ja.Add(cleaned);
                }
            }
        }
        if (ja.Count == 0) return null;
        var result = new JObject { ["ja"] = new JArray(ja) };
        if (zh.Count > 0) result["zh"] = new JArray(zh);
        return result;
    }

    static JObject MergeAliases(IEnumerable<JObject> items)
    {
        var ja = new List<string>();
        var zh = new List<string>();
        foreach (var item in items.Where(x => x != null))
        {
            if (item["ja"] is JArray jaList)
                foreach (var v in jaList.Select(x => (string)x).Where(x => !string.IsNullOrEmpty(x) && !ja.Contains(x))) ja.Add(v);
            if (item["zh"] is JArray zhList)
                foreach (var v in zhList.Select(x => (string)x).Where(x => !string.IsNullOrEmpty(x) && !zh.Contains(x))) zh.Add(v);
        }
        if (ja.Count == 0) return null;
        var result = new JObject { ["ja"] = new JArray(ja) };
        if (zh.Count > 0) result["zh"] = new JArray(zh);
        return result;
    }

    static IEnumerable<(string source, string target)> SplitCharacterName(string source, string target)
    {
        var ja = JapaneseDot.Split(source ?? "");
        var zh = ChineseDot.Split(target ?? "");
        if (ja.Length < 2 || ja.Length != zh.Length || ja.Any(string.IsNullOrWhiteSpace) || zh.Any(string.IsNullOrWhiteSpace))
            yield break;
        for (int i = 0; i < ja.Length; i++)
        {
            var s = ja[i].Trim();
            var t = zh[i].Trim();
            if (s.Length < 2 || !IsJapaneseName(s) || !IsChinese(t)) continue;
            // Skip short middle particles such as フォン (von) or ド (de) in 3+ part names.
            if (i > 0 && i < ja.Length - 1 && (s.Length <= 3 || t.Length == 1)) continue;
            yield return (s, t);
        }
    }

    (Dictionary<string, string> parts, List<string> fullNames) NameParts(JArray known, JArray pending = null)
    {
        bool IsRootAuthoritative(JToken t) => Valid(t) && (string)t["language"] == "ja" &&
            (bool?)t["derived"] != true && ((bool?)t["manual"] != false || (string)t["origin"] == "bangumi");
        var roots = known.Where(IsRootAuthoritative).ToList();
        if (!cfg.TERMINOLOGY_AUTO_APPLY && pending != null)
        {
            var seen = roots.Select(t => (string)t["source"]).ToHashSet();
            roots.AddRange(pending.Where(t => Valid(t) && (string)t["language"] == "ja" &&
                (string)t["origin"] == "bangumi" && (bool?)t["derived"] != true && !seen.Contains((string)t["source"])));
        }
        var rootNames = roots.Select(t => (string)t["source"]).ToHashSet();
        var fullNames = new List<string>();
        var candidates = new List<(string source, string target)>();
        foreach (var root in roots)
        {
            var source = (string)root["source"];
            var split = SplitCharacterName(source, (string)root["target"]).ToList();
            if (split.Count == 0) continue;
            fullNames.Add(source);
            candidates.AddRange(split.Where(p => !rootNames.Contains(p.source)));
        }
        var parts = candidates.Distinct().GroupBy(x => x.source)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().target);
        return (parts, fullNames);
    }

    static JObject DerivedPartTerm(string source, string target) => new()
    {
        ["source"] = source,
        ["target"] = target,
        ["language"] = "ja",
        ["category"] = "角色",
        ["origin"] = "bangumi",
        ["derived"] = true
    };

    async Task<JObject> BangumiSubject(string name, string date, bool forTerms, CancellationToken ct)
    {
        static string Normalize(string title) => new((title ?? "").Normalize(NormalizationForm.FormKC)
            .Where(char.IsLetterOrDigit).ToArray());
        var title = Normalize(name);
        if (title.Length == 0 || !DateOnly.TryParse(date, out var premiere)) return null;
        var key = "bgm:anime:" + name;
        var data = await Locked(key, async () =>
        {
            var cached = db.Get(Meta, key, Math.Max(1, cfg.CACHE_TTL_HOURS));
            if (cached != null) return JObject.Parse(cached);
            var body = new { keyword = name, filter = new { type = new[] { 2 } } };
            var response = await Send("https://api.bgm.tv/v0/search/subjects?limit=25", ct, body, userAgent: BangumiAgent);
            db.Put(Meta, key, response.ToString(Formatting.None));
            return response;
        }, ct);

        bool Matches(JObject subject)
        {
            if ((int?)subject["type"] != 2 || (string)subject["platform"] != "TV") return false;
            var candidate = Normalize((string)subject["name"]);
            // Split-season covers can have a season suffix. For terms require the full
            // title, allowing for late-night premieres listed on adjacent dates.
            if (!forTerms) return (string)subject["date"] == date && candidate.StartsWith(title, StringComparison.OrdinalIgnoreCase);
            return candidate.Equals(title, StringComparison.OrdinalIgnoreCase) &&
                DateOnly.TryParse((string)subject["date"], out var aired) && Math.Abs(aired.DayNumber - premiere.DayNumber) <= 1;
        }
        var matches = data.SelectTokens("data[*]").OfType<JObject>().Where(Matches).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    async Task<string> BangumiSeasonCover(string name, string date, CancellationToken ct)
    {
        var subject = await BangumiSubject(name, date, forTerms: false, ct);
        var url = (string)subject?["images"]?["large"];
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && BangumiCover(uri) ? url : null;
    }

    static Dictionary<string, string> EnglishCharacterNames(JObject show, JArray cast)
    {
        static string Actor(string value) => new((value ?? "").Normalize(NormalizationForm.FormKC)
            .Where(c => !char.IsWhiteSpace(c)).ToArray());
        static string Role(string value)
        {
            var name = value?.Trim() ?? "";
            if (name.EndsWith("(voice)", StringComparison.OrdinalIgnoreCase)) name = name[..^7].TrimEnd();
            return name;
        }

        // A voice actor can play several characters. Never pair by cast order or by transliteration.
        var japanese = cast.OfType<JObject>().SelectMany(x => x.SelectTokens("actors[*].name")
            .Select(a => (actor: Actor((string)a), role: CleanJapaneseName((string)x["name"]))))
            .Where(x => x.actor.Length > 0).Distinct().ToLookup(x => x.actor, x => x.role);
        var english = show.SelectTokens("credits.cast[*]").OfType<JObject>()
            .Select(x => (actor: Actor((string)x["original_name"]), role: Role((string)x["character"])))
            .Distinct().ToLookup(x => x.actor, x => x.role);
        var pairs = japanese.Where(g => g.Count() == 1 && english[g.Key].Count() == 1)
            .Select(g => (ja: g.Single(), en: english[g.Key].Single()))
            .Where(x => !string.IsNullOrEmpty(x.ja) && IsEnglish(x.en) && x.en.IndexOfAny(['/', ',', '(', ')', '&']) < 0)
            .Distinct().ToList();
        var byEnglish = pairs.ToLookup(x => x.en, StringComparer.OrdinalIgnoreCase);
        return pairs.GroupBy(x => x.ja).Where(g => g.Count() == 1 && byEnglish[g.Single().en].Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().en);
    }

    async Task AddBangumiTerms(string id, JObject show, List<string> input, CancellationToken ct)
    {
        if ((string)show["original_language"] is not (null or "ja")) return;
        var subject = await BangumiSubject((string)show["original_name"], (string)show["first_air_date"], forTerms: true, ct);
        if ((int?)subject?["id"] is not int subjectId || subjectId <= 0) return;
        input.Add((string)subject["summary"]);

        // The large response pairs character names with translations in one request.
        var detail = await Send($"https://api.bgm.tv/subject/{subjectId}?responseGroup=large", ct, userAgent: BangumiAgent);
        if ((int?)detail["id"] != subjectId || detail["crt"] is not JArray cast) return;
        var entries = cast.OfType<JObject>()
            .Select(x =>
            {
                var source = CleanJapaneseName((string)x["name"]);
                var target = CleanChineseName((string)x["name_cn"]);
                return (source, target, aliases: BangumiAliases(x, source, target));
            })
            .Where(x => IsJapaneseName(x.source) && IsChinese(x.target))
            .GroupBy(x => x.source)
            .Where(g => g.Select(x => x.target).Distinct().Count() == 1)
            .Select(g => (source: g.Key, target: g.First().target, aliases: MergeAliases(g.Select(x => x.aliases))))
            .ToList();
        if (entries.Count == 0) return;
        var aliases = EnglishCharacterNames(show, cast);
        var charAliases = entries.Where(x => x.aliases != null).ToDictionary(x => x.source, x => x.aliases);
        var terms = new JArray();
        foreach (var entry in entries)
        {
            var term = new JObject
            {
                ["source"] = entry.source,
                ["target"] = entry.target,
                ["language"] = "ja",
                ["category"] = "角色",
                ["origin"] = "bangumi"
            };
            if (aliases.TryGetValue(entry.source, out var english)) term["english"] = english;
            if (entry.aliases != null) term["aliases"] = entry.aliases;
            terms.Add(term);
        }
        var cleanedSources = entries.Select(x => x.source).ToHashSet();
        await Locked("terms" + id, () =>
        {
            var key = Hash("bgm:cast", id);
            var fingerprint = Hash("v2", subjectId, cfg.TERMINOLOGY_AUTO_APPLY, terms);
            if (db.Get(Records, key) == fingerprint) return Task.FromResult(false);
            var known = db.List(Terms, id);
            var pending = db.List(Conflict, id);
            if (cfg.TERMINOLOGY_AUTO_APPLY)
            {
                // Remove old un-normalized Bangumi duplicates such as "シャロ ・ホワイト".
                foreach (var stale in known.Concat(pending).Where(t => (string)t["language"] == "ja" &&
                    (bool?)t["manual"] == false && (string)t["origin"] == "bangumi" &&
                    !cleanedSources.Contains((string)t["source"]) && cleanedSources.Contains(CleanJapaneseName((string)t["source"]))).ToList())
                    stale.Remove();
            }
            foreach (JObject term in terms) MergeTerm(known, pending, (JObject)term.DeepClone(), fromBangumi: true);
            if (cfg.TERMINOLOGY_AUTO_APPLY)
            {
                // Keep a manually edited Japanese translation as the target of its English alias.
                foreach (var term in known.Where(t => (string)t["language"] == "ja" && (bool?)t["manual"] != false))
                {
                    if (aliases.TryGetValue((string)term["source"], out var english)) term["english"] = english;
                    if (charAliases.TryGetValue((string)term["source"], out var aliasInfo)) term["aliases"] = aliasInfo.DeepClone();
                }
                var linked = EnglishAliases(known).Select(Key).ToHashSet();
                foreach (var term in known.Concat(pending).Where(t => (bool?)t["manual"] == false &&
                    (string)t["category"] is null or "角色" && linked.Contains(Key(t))).ToList())
                    term.Remove();
            }
            // Correct any already-existing partial character names (e.g., リノキス from リノキス・ファンク).
            var (parts, _) = NameParts(known, pending);
            foreach (var src in known.Concat(pending)
                .Where(t => (string)t["language"] == "ja" && parts.ContainsKey((string)t["source"]))
                .Select(t => (string)t["source"]).Distinct().ToList())
                MergeTerm(known, pending, DerivedPartTerm(src, parts[src]), fromBangumi: true);
            db.Put(Terms, id, known.ToString());
            db.Put(Conflict, id, pending.ToString());
            db.Put(Records, key, fingerprint);
            return Task.FromResult(true);
        }, ct);
    }
}
