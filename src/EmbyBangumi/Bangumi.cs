using static EmbyBangumi.Store;

namespace EmbyBangumi;

public sealed partial class Client
{
    static bool BangumiCover(Uri uri) => uri.Host == "lain.bgm.tv" &&
        uri.AbsolutePath.StartsWith("/pic/cover/l/", StringComparison.Ordinal);

    async Task<string> BangumiSeasonCover(string name, string date, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(date)) return null;
        var key = "bgm:anime:" + name;
        var data = await Locked(key, async () =>
        {
            var cached = db.Get(Meta, key, Math.Max(1, cfg.CACHE_TTL_HOURS));
            if (cached != null) return JObject.Parse(cached);
            var body = new { keyword = name, filter = new { type = new[] { 2 } } };
            var response = await Send("https://api.bgm.tv/v0/search/subjects?limit=25", ct, body,
                userAgent: $"rammiah/EmbyBangumi/{typeof(Client).Assembly.GetName().Version}");
            db.Put(Meta, key, response.ToString(Formatting.None));
            return response;
        }, ct);

        // A split TMDB season may have a different number than the Bangumi title.
        // Require a unique title and premiere match, regardless of search rank.
        static string Normalize(string title) => new((title ?? "").Normalize(NormalizationForm.FormKC)
            .Where(char.IsLetterOrDigit).ToArray());
        var title = Normalize(name);
        if (title.Length == 0) return null;
        var matches = data.SelectTokens("data[*]").Where(x => (int?)x["type"] == 2 &&
            (string)x["date"] == date && (string)x["platform"] == "TV" &&
            Normalize((string)x["name"]).StartsWith(title, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (matches.Count != 1) return null;
        var url = (string)matches[0]["images"]?["large"];
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && BangumiCover(uri) ? url : null;
    }
}
