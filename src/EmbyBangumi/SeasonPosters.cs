using MediaBrowser.Model.Entities;
using static EmbyBangumi.Store;

namespace EmbyBangumi;

public sealed partial class Client
{
    static bool AllowedImage(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort &&
        (uri.Host is "image.tmdb.org" or "artworks.thetvdb.com" or "assets.fanart.tv" || BangumiCover(uri));

    Task<JObject> ArtworkData(string path, bool fanart, CancellationToken ct) =>
        Locked("art:" + path, async () =>
        {
            var key = "art:" + path;
            var cache = db.Get(Meta, key, Math.Max(1, cfg.CACHE_TTL_HOURS));
            if (cache != null) return JObject.Parse(cache);
            JObject data;
            if (fanart)
                data = await Send("https://webservice.fanart.tv/v3/" + path, ct, fanartKey: cfg.FANART_API_KEY);
            else
            {
                if (bearer == null) await Login(ct);
                try { data = await Send(Tv + path, ct, token: bearer); }
                catch (UnauthorizedAccessException)
                {
                    await Login(ct);
                    data = await Send(Tv + path, ct, token: bearer);
                }
            }
            db.Put(Meta, key, data.ToString(Formatting.None));
            return data;
        }, ct);

    public async Task<List<RemoteImageInfo>> SeriesArtwork(string tmdbId, CancellationToken ct)
    {
        var result = new List<RemoteImageInfo>();
        bool tvdb = !string.IsNullOrWhiteSpace(cfg.TVDB_API_KEY);
        bool fanart = !string.IsNullOrWhiteSpace(cfg.FANART_API_KEY);
        if (!tvdb && !fanart) return result;

        void Add(string url, string lang, ImageType type, int? width = null, int? height = null)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !AllowedImage(uri)) return;
            if (result.Any(x => x.Type == type && x.Url == url)) return;
            result.Add(new RemoteImageInfo
            {
                Url = url,
                Type = type,
                ProviderName = "EmbyBangumi",
                Width = width,
                Height = height,
                Language = Images.NormalizeLanguage(lang)
            });
        }

        JObject show;
        try
        {
            show = await Tmdb($"tv/{tmdbId}?append_to_response=external_ids", ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            warn("无法获取剧集信息 " + e.GetType().Name);
            return result;
        }

        if (!int.TryParse((string)show["external_ids"]?["tvdb_id"], out var id) || id <= 0) return result;

        if (tvdb)
        {
            try
            {
                var series = await ArtworkData($"series/{id}/extended", false, ct);
                foreach (var art in series.SelectTokens("data.artworks[*]").OrderByDescending(x => (double?)x["score"]))
                {
                    var type = (int?)art["type"];
                    var w = (int?)art["width"];
                    var h = (int?)art["height"];
                    if (type == 1) Add((string)art["image"], (string)art["language"], ImageType.Banner, w, h);
                    else if (type == 2 && h > w) Add((string)art["image"], (string)art["language"], ImageType.Primary, w, h);
                    else if (type == 23) Add((string)art["image"], (string)art["language"], ImageType.Logo, w, h);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { warn("TheTVDB 剧集图片查询失败 " + e.GetType().Name); }
        }

        if (fanart)
        {
            try
            {
                var images = await ArtworkData($"tv/{id}", true, ct);
                void AddFanart(string key, ImageType type, int? w = null, int? h = null)
                {
                    foreach (var art in images.SelectTokens(key + "[*]")
                        .OrderByDescending(x => int.TryParse((string)x["likes"], out var likes) ? likes : 0))
                        Add((string)art["url"], (string)art["lang"], type, w, h);
                }
                AddFanart("tvbanner", ImageType.Banner, 1000, 185);
                AddFanart("tvthumb", ImageType.Thumb, 1000, 562);
                AddFanart("hdtvlogo", ImageType.Logo, 800, 310);
                AddFanart("clearlogo", ImageType.Logo, 400, 155);
                AddFanart("tvposter", ImageType.Primary, 1000, 1426);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { warn("fanart.tv 剧集图片查询失败 " + e.GetType().Name); }
        }

        return result;
    }

    public async Task<List<RemoteImageInfo>> SeasonPosters(string tmdbId, int season, CancellationToken ct)
    {
        var result = new List<RemoteImageInfo>();
        bool tvdb = !string.IsNullOrWhiteSpace(cfg.TVDB_API_KEY);
        bool fanart = !string.IsNullOrWhiteSpace(cfg.FANART_API_KEY);
        if (!tvdb && !fanart && season <= 0) return result;

        void Add(string url, string lang, int? width = null, int? height = null)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !AllowedImage(uri)) return;
            if (result.Any(x => x.Url == url)) return;
            result.Add(new RemoteImageInfo
            {
                Url = url,
                Type = ImageType.Primary,
                ProviderName = "EmbyBangumi",
                Width = width,
                Height = height,
                Language = Images.NormalizeLanguage(lang)
            });
        }

        JObject show;
        try
        {
            show = await Tmdb($"tv/{tmdbId}?append_to_response=external_ids", ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            warn("无法获取剧集信息 " + e.GetType().Name);
            return result;
        }

        var hasId = int.TryParse((string)show["external_ids"]?["tvdb_id"], out var id) && id > 0;
        if (tvdb && hasId)
        {
            JToken match = null;
            try
            {
                var series = await ArtworkData($"series/{id}/extended", false, ct);
                match = series.SelectTokens("data.seasons[*]").FirstOrDefault(x =>
                    (int?)x["number"] == season && ((string)x["type"]?["type"] == "official" ||
                    (string)x["type"]?["name"] == "Aired Order"));
                if ((int?)match?["id"] is int seasonId)
                {
                    var details = await ArtworkData($"seasons/{seasonId}/extended", false, ct);
                    foreach (var art in details.SelectTokens("data.artwork[*]").OrderByDescending(x => (double?)x["score"]))
                    {
                        var w = (int?)art["width"];
                        var h = (int?)art["height"];
                        if (w >= h || (!(h > w) && (int?)art["type"] != 7)) continue;
                        Add((string)art["image"], (string)art["language"], w, h);
                    }
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { warn("TheTVDB 季海报查询失败 " + e.GetType().Name); }
            if (match != null) Add((string)match["image"], null);
        }

        if (fanart && hasId)
        {
            try
            {
                var images = await ArtworkData($"tv/{id}", true, ct);
                foreach (var art in images.SelectTokens("seasonposter[*]"))
                    if (int.TryParse((string)art["season"], out var number) && number == season)
                        Add((string)art["url"], (string)art["lang"]);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { warn("fanart.tv 季海报查询失败 " + e.GetType().Name); }
        }

        if (result.Count == 0 && season > 0 && show.SelectTokens("genres[*].id").Any(x => (int?)x == 16))
        {
            try
            {
                var rows = await Episodes(tmdbId, ct);
                var date = rows.FirstOrDefault(x => x.Season == season && x.Number == 1)?.Date;
                var cover = await BangumiSeasonCover((string)show["original_name"], date, ct);
                if (cover != null) Add(cover, null);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { warn("Bangumi 季海报查询失败 " + e.GetType().Name); }
        }

        var order = (string.IsNullOrWhiteSpace(cfg.IMAGE_LANGUAGES) ? "zh,ja,en" : cfg.IMAGE_LANGUAGES)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(Images.NormalizeLanguage)
            .Where(x => x != null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        order.Add(null);
        return result.OrderBy(x => order.Contains(x.Language) ? order.IndexOf(x.Language) : int.MaxValue).ToList();
    }
}
