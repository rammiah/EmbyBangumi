using static EmbyBangumi.Store;

namespace EmbyBangumi;

public sealed partial class Client
{
    static bool BangumiCover(Uri uri) => uri.Host == "lain.bgm.tv" &&
        uri.AbsolutePath.StartsWith("/pic/cover/l/", StringComparison.Ordinal);

    static readonly string BangumiAgent = $"rammiah/EmbyBangumi/{typeof(Client).Assembly.GetName().Version}";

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
            .Select(a => (actor: Actor((string)a), role: ((string)x["name"])?.Trim())))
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
        static bool IsJapaneseName(string name) => !string.IsNullOrEmpty(name) &&
            (ChineseIdeograph.IsMatch(name) || name.Any(c => c is >= 'ぁ' and <= 'ヿ' or >= 'ｦ' and <= 'ﾟ'));
        var names = cast.OfType<JObject>()
            .Select(x => (source: ((string)x["name"])?.Trim(), target: ((string)x["name_cn"])?.Trim()))
            .Where(x => IsJapaneseName(x.source) && IsChinese(x.target))
            .Distinct().GroupBy(x => x.source).Where(g => g.Count() == 1).Select(g => g.Single());
        var terms = JArray.FromObject(names.Select(x => new
        {
            x.source,
            x.target,
            language = "ja",
            category = "角色",
            origin = "bangumi"
        }));
        if (terms.Count == 0) return;
        var aliases = EnglishCharacterNames(show, cast);
        foreach (JObject term in terms)
            if (aliases.TryGetValue((string)term["source"], out var english)) term["english"] = english;
        await Locked("terms" + id, () =>
        {
            var key = Hash("bgm:cast", id);
            var fingerprint = Hash(subjectId, cfg.TERMINOLOGY_AUTO_APPLY, terms);
            if (db.Get(Records, key) == fingerprint) return Task.FromResult(false);
            var known = db.List(Terms, id);
            var pending = db.List(Conflict, id);
            foreach (JObject term in terms) MergeTerm(known, pending, term, fromBangumi: true);
            if (cfg.TERMINOLOGY_AUTO_APPLY)
            {
                // Keep a manually edited Japanese translation as the target of its English alias.
                foreach (var term in known.Where(t => (string)t["language"] == "ja" && (bool?)t["manual"] != false))
                    if (aliases.TryGetValue((string)term["source"], out var english)) term["english"] = english;
                var linked = EnglishAliases(known).Select(Key).ToHashSet();
                foreach (var term in known.Concat(pending).Where(t => (bool?)t["manual"] == false &&
                    (string)t["category"] is null or "角色" && linked.Contains(Key(t))).ToList())
                    term.Remove();
            }
            db.Put(Terms, id, known.ToString());
            db.Put(Conflict, id, pending.ToString());
            db.Put(Records, key, fingerprint);
            return Task.FromResult(true);
        }, ct);
    }
}
