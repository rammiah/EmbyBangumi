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
        await Locked("terms" + id, () =>
        {
            var key = Hash("bgm:cast", id);
            var fingerprint = Hash(subjectId, cfg.TERMINOLOGY_AUTO_APPLY, terms);
            if (db.Get(Records, key) == fingerprint) return Task.FromResult(false);
            var known = db.List(Terms, id);
            var pending = db.List(Conflict, id);
            foreach (JObject term in terms) MergeTerm(known, pending, term, fromBangumi: true);
            db.Put(Terms, id, known.ToString());
            db.Put(Conflict, id, pending.ToString());
            db.Put(Records, key, fingerprint);
            return Task.FromResult(true);
        }, ct);
    }
}
