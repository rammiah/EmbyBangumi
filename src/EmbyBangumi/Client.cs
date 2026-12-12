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
    async Task<JObject> Send(string url, CancellationToken ct, object body = null, string token = null, string fanartKey = null)
    {
        for (int i = 0; ; i++)
        {
            using var req = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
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
    const string Tv = "https://api4.thetvdb.com/v4/";
    string bearer;
    public async Task Login(CancellationToken ct)
    {
        var auth = new JObject { { "apikey", cfg.TVDB_API_KEY } };
        if (!string.IsNullOrWhiteSpace(cfg.TVDB_PIN)) auth["pin"] = cfg.TVDB_PIN;
        bearer = (string)(await Send(Tv + "login", ct, auth))["data"]?["token"] ?? throw new UnauthorizedAccessException();
    }
    async Task<List<EpisodeRow>> Official(string id, CancellationToken ct)
    {
        var rows = new List<EpisodeRow>();
        for (int page = 0; ; page++)
        {
            if (bearer == null) await Login(ct);
            var url = Tv + "series/" + id + "/episodes/official?page=" + page;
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
        var key = "v2:" + id + ":" + official;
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
            var tv = await Official(tvId, ct);
            // Fetch individual external IDs only for ambiguous dates to limit requests.
            foreach (var x in rows.Where(r => string.IsNullOrEmpty(r.Date) || tv.Count(y => y.Date == r.Date) != 1 || rows.Count(y => y.Date == r.Date) != 1))
            {
                var ids = await Tmdb($"tv/{id}/season/{x.S}/episode/{x.E}/external_ids", ct);
                x.TvId = (string)ids["tvdb_id"];
            }
            result = Mapping.Match(rows, tv);
            if (result.Count != rows.Count) warn($"TMDB {id} matched {result.Count}/{rows.Count}");
        }
        if (result.Count > 0) db.Put(Map, key, JsonConvert.SerializeObject(result));
        return result;
    }, ct);
    public async Task<MediaBrowser.Common.Net.HttpResponseInfo> Image(string url, CancellationToken ct)
    {
        var uri = new Uri(url);
        if (!AllowedImage(uri)) throw new ArgumentException();
        var res = await http.GetAsync(uri, ct);
        res.EnsureSuccessStatusCode();
        return new(new IDisposable[] { res }) { Content = await res.Content.ReadAsStreamAsync(), ContentType = res.Content.Headers.ContentType.MediaType, StatusCode = res.StatusCode };
    }
}
