using static EmbyBangumi.Store;
namespace EmbyBangumi;

public sealed partial class Client
{
    readonly Settings cfg;
    readonly Store db;
    readonly HttpClient http;
    readonly Action<string> warn;
    readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new();
    readonly SemaphoreSlim translate, extract;
    public Client(Settings settings, Store store, HttpClient transport = null, Action<string> log = null)
    {
        cfg = settings; db = store; warn = log ?? (_ => { });
        translate = new(Math.Max(1, cfg.TRANSLATION_MAX_CONCURRENCY));
        extract = new(Math.Max(1, cfg.TERMINOLOGY_MAX_CONCURRENCY));
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (!string.IsNullOrWhiteSpace(cfg.HTTP_PROXY_URL)) handler.Proxy = new System.Net.WebProxy(cfg.HTTP_PROXY_URL);
        http = transport ?? new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
    }
    public async Task<T> Locked<T>(string key, Func<Task<T>> work, CancellationToken ct)
    {
        var gate = locks.GetOrAdd(key, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct);
        try { return await work(); } finally { gate.Release(); }
    }
    async Task<JObject> Send(string url, CancellationToken ct, object body = null, string token = null, string fanartKey = null, string userAgent = null)
    {
        for (int i = 0; ; i++)
        {
            using var req = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
            if (userAgent != null) req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            if (fanartKey != null) req.Headers.Add("api-key", fanartKey);
            if (body != null) req.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
            if (token != null) req.Headers.Authorization = new("Bearer", token);
            using var res = await http.SendAsync(req, ct);
            if (((int)res.StatusCode == 429 || (int)res.StatusCode >= 500) && i < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, res.Headers.RetryAfter?.Delta?.TotalSeconds ?? (i + 1) * 2)), ct); continue;
            }
            if ((int)res.StatusCode == 401) throw new UnauthorizedAccessException();
            res.EnsureSuccessStatusCode();
            return JObject.Parse(await res.Content.ReadAsStringAsync());
        }
    }
    public Task<JObject> Tmdb(string path, CancellationToken ct, bool fresh = false) => Locked("tm" + path, async () =>
    {
        if (string.IsNullOrWhiteSpace(cfg.TMDB_API_KEY)) throw new InvalidOperationException("缺少 TMDB API Key");
        string json = fresh ? null : db.Get(Meta, path, Math.Max(1, cfg.CACHE_TTL_HOURS));
        if (json != null) return JObject.Parse(json);
        var data = await Send("https://api.themoviedb.org/3/" + path + (path.Contains("?") ? "&" : "?") + "api_key=" + Uri.EscapeDataString(cfg.TMDB_API_KEY), ct);
        db.Put(Meta, path, data.ToString(Formatting.None));
        return data;
    }, ct);
    public async Task<IEnumerable<JToken>> SearchShows(string name, int? year, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(nameof(name));
        var path = "search/tv?language=" + Uri.EscapeDataString(cfg.TMDB_LANGUAGE ?? "zh-CN")
            + "&query=" + Uri.EscapeDataString(name.Trim()) + (year.HasValue ? "&first_air_date_year=" + year : "");
        var list = (await Tmdb(path, ct))["results"];
        var countries = (cfg.TMDB_COUNTRIES ?? "").Split(',');
        return list.OrderByDescending(x => x["origin_country"]?.Any(c => countries.Contains((string)c)) == true);
    }
    const string Tv = "https://api4.thetvdb.com/v4/";
    string bearer;
    public async Task Login(CancellationToken ct)
    {
        var auth = new JObject { { "apikey", cfg.TVDB_API_KEY } };
        if (!string.IsNullOrWhiteSpace(cfg.TVDB_PIN)) auth["pin"] = cfg.TVDB_PIN;
        bearer = (string)(await Send(Tv + "login", ct, auth))["data"]?["token"] ?? throw new UnauthorizedAccessException();
    }
    async Task<List<EpisodeRow>> TvdbEpisodes(string id, string order, CancellationToken ct)
    {
        var rows = new List<EpisodeRow>();
        for (int page = 0; ; page++)
        {
            if (bearer == null) await Login(ct);
            var url = Tv + "series/" + id + $"/episodes/{order}?page={page}";
            JObject result;
            try { result = await Send(url, ct, null, bearer); }
            catch (UnauthorizedAccessException) { await Login(ct); result = await Send(url, ct, null, bearer); }
            rows.AddRange(result["data"]["episodes"].Select(x => EpisodeRow.Read(x, true)));
            if (string.IsNullOrEmpty((string)result["links"]?["next"])) return rows;
        }
    }
    public Task<List<EpisodeRow>> Episodes(string id, CancellationToken ct) => Locked("series" + id, async () =>
    {
        var official = !string.IsNullOrWhiteSpace(cfg.TVDB_API_KEY);
        var key = official ? $"v5:official:{id}" : $"v3:{id}:False";
        var cached = db.Get(Map, key, Math.Max(1, cfg.CACHE_TTL_HOURS));
        if (cached != null) return JsonConvert.DeserializeObject<List<EpisodeRow>>(cached);
        var series = await Tmdb($"tv/{id}?append_to_response=external_ids", ct);
        var rows = new List<EpisodeRow>();
        foreach (var s in series["seasons"])
        {
            var season = await Tmdb($"tv/{id}/season/{s["season_number"]}?language=ja-JP", ct);
            rows.AddRange(season["episodes"].Select(x => EpisodeRow.Read(x)));
        }
        // Assign the original ordinal before matching. Dropped ambiguous rows must not shift later episodes.
        int absolute = 0;
        foreach (var row in rows.Where(x => x.S > 0).OrderBy(x => x.S).ThenBy(x => x.E))
            row.Absolute = ++absolute;
        List<EpisodeRow> result;
        if (!official) result = Mapping.Split(rows);
        else
        {
            var tvId = (string)series["external_ids"]?["tvdb_id"] ?? throw new InvalidOperationException("缺少 TVDB 关联");
            var tv = await TvdbEpisodes(tvId, "official", ct);
            await ResolveAmbiguousIds(id, rows, tv, ct);
            result = Mapping.Match(rows, tv);
            var candidates = Mapping.SpecialCandidates(rows, tv, result);
            if (candidates.Count > 0)
            {
                try
                {
                    var absoluteOrder = await TvdbEpisodes(tvId, "absolute", ct);
                    Mapping.MatchAbsoluteSpecials(candidates, absoluteOrder, result);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    warn($"TVDB {tvId} Absolute Order 查询失败 {e.GetType().Name}");
                }
            }
            if (result.Count != rows.Count) warn($"TMDB {id} matched {result.Count}/{rows.Count}");
        }
        if (result.Count > 0) db.Put(Map, key, JsonConvert.SerializeObject(result));
        return result;
    }, ct);
    public Task<JObject> EpisodeDetails(string id, EpisodeRow row, CancellationToken ct) =>
        Tmdb($"tv/{id}/season/{row.S}/episode/{row.E}?language=zh-CN&append_to_response=external_ids", ct);

    // Bound concurrent lookups across simultaneous library scans.
    readonly SemaphoreSlim lookupSlots = new(4);
    async Task ResolveAmbiguousIds(string id, List<EpisodeRow> rows, List<EpisodeRow> tv, CancellationToken ct)
    {
        // A special and a regular episode can air on the same day without competing.
        static (bool, string) Airing(EpisodeRow x) => (x.S == 0, x.Date);
        var localDates = rows.ToLookup(Airing);
        var officialDates = tv.ToLookup(Airing);
        var pending = new List<EpisodeRow>();
        var ttl = Math.Max(1, cfg.CACHE_TTL_HOURS);
        foreach (var row in rows)
        {
            if (!string.IsNullOrEmpty(row.TvId)) continue;
            var key = Airing(row);
            if (!string.IsNullOrEmpty(row.Date) && localDates[key].Count() == 1 && officialDates[key].Count() == 1)
                continue;

            // Reuse v1.0.1's cached lookups until they expire, including known null IDs.
            var cached = db.Get(Meta, $"tv/{id}/season/{row.S}/episode/{row.E}/external_ids", ttl);
            if (cached != null) row.TvId = (string)JObject.Parse(cached)["tvdb_id"];
            else pending.Add(row);
        }

        await Parallel.ForEachAsync(pending, new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = 4
        }, async (row, token) =>
        {
            await lookupSlots.WaitAsync(token);
            try
            {
                var details = await EpisodeDetails(id, row, token);
                row.TvId = (string)details["external_ids"]?["tvdb_id"];
            }
            finally { lookupSlots.Release(); }
        });
    }

    public async Task<MediaBrowser.Common.Net.HttpResponseInfo> Image(string url, CancellationToken ct)
    {
        var uri = new Uri(url);
        if (!AllowedImage(uri)) throw new ArgumentException();
        var res = await http.GetAsync(uri, ct);
        res.EnsureSuccessStatusCode();
        return new(new IDisposable[] { res }) { Content = await res.Content.ReadAsStreamAsync(), ContentType = res.Content.Headers.ContentType.MediaType, StatusCode = res.StatusCode };
    }
}
