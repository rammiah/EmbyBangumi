global using MediaBrowser.Controller.Entities;
global using MediaBrowser.Controller.Entities.TV;
global using MediaBrowser.Controller.Providers;
global using MediaBrowser.Common.Net;
global using MediaBrowser.Model.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Configuration;
using System.Text.RegularExpressions;
using static EmbyBangumi.Plugin;

namespace EmbyBangumi;

public static class Naming
{
    // A stale season.nfo can make Emby pass season 1 for an S00 directory.
    public static int? SeasonNumber(string path, int? index) =>
        Regex.IsMatch(path ?? "", @"(?i)(?:^|[/\\])(?:s0+|season[ ._-]*0+|specials?|特别篇|第[零0]+季)[/\\]*$") ? 0 : index;

    public static (int? season, int? episode) Parse(string path, int? s = null, int? e = null)
    {
        path ??= "";
        var start = path.LastIndexOfAny(['/', '\\']) + 1;
        var m = Regex.Match(path[start..], @"(?i)(?<![a-z0-9])S(\d{1,4})E(\d{1,6})(?!\d)");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (SeasonNumber(path[..start], s), e);
    }
    public static (string name, int? year, string id) SeriesFolder(string path, bool file = false)
    {
        var parts = (path ?? "").Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        int i = parts.Length - (file ? 2 : 1);
        while (i >= 0 && Regex.IsMatch(parts[i], @"(?i)^(?:season[ ._-]*\d+|s\d+|specials?|特别篇|第[零一二三四五六七八九十\d]+季)$")) i--;
        var name = i < 0 ? "" : parts[i];
        var id = Regex.Match(name, @"(?i)[\[{]tmdb(?:id)?[-= ](\d+)[\]}]");
        var year = Regex.Match(name, @"[（(](\d{4})[）)]");
        return (Regex.Replace(name.Remove(id.Index, id.Length), @"[（(]\d{4}[）)]", "").Trim(), year.Success ? int.Parse(year.Groups[1].Value) : null, id.Success ? id.Groups[1].Value : null);
    }
    public static EpisodeRow Find(List<EpisodeRow> rows, int? s, int? e) => rows.FirstOrDefault(r => r.Season == s && r.Number == e)
        ?? rows.FirstOrDefault(r => r.Season == 0 && r.S > 0 && r.S == s && r.E == e)
        ?? (s == 1 && e > rows.Where(r => r.Season == 1).Select(r => r.Number).DefaultIfEmpty().Max()
            ? rows.FirstOrDefault(r => r.Absolute == e || (r.Absolute == 0 && r.S == 1 && r.E == e)) : null);

    public static bool HasNativeSeason(List<EpisodeRow> rows, EpisodeRow row) =>
        (row.S == 0) == (row.Season == 0) && rows.Where(x => (x.Season == 0) == (row.Season == 0))
            .All(x => (x.S == row.S) == (x.Season == row.Season));
}
public abstract class Provider<T, L> : IRemoteMetadataProvider<T, L> where T : BaseItem, IHasLookupInfo<L>, new() where L : ItemLookupInfo, new()
{
    public string Name => "EmbyBangumi";
    public Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken ct) => Api.Image(url, ct);
    protected abstract Task<T> Load(L info, CancellationToken ct);
    public async Task<MetadataResult<T>> GetMetadata(L info, CancellationToken ct)
    {
        try
        {
            var item = await Load(info, ct);
            if (item != null)
            {
                item.Name = MetadataText.Clean(item.Name);
                item.OriginalTitle = MetadataText.Clean(item.OriginalTitle);
                item.Overview = MetadataText.Clean(item.Overview);
            }
            var result = new MetadataResult<T> { Item = item, HasMetadata = item != null, Provider = Name };
            if (item is Series show)
            {
                var data = await Api.Tmdb($"tv/{show.ProviderIds["Tmdb"]}?language=zh-CN&append_to_response=credits", ct);
                foreach (var p in data.SelectTokens("credits.cast[*]"))
                {
                    var person = new PersonInfo { Name = (string)p["name"], Role = (string)p["character"], Type = PersonType.Actor, ImageUrl = Picture(p["profile_path"]) };
                    person.ProviderIds["Tmdb"] = (string)p["id"]; result.AddPerson(person);
                }
            }
            return result;
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { Log("刮削失败 " + e.GetType().Name); return new(); }
    }
    public virtual async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(L info, CancellationToken ct)
    {
        var result = await GetMetadata(info, ct);
        return result.HasMetadata ? new[] { result.ToRemoteSearchResult(Name) } : Array.Empty<RemoteSearchResult>();
    }
    protected static T Read(JObject data)
    {
        var item = new T { Name = (string)data["name"], OriginalTitle = (string)data["original_name"], Overview = (string)data["overview"], CommunityRating = (float?)data["vote_average"] };
        if (DateTimeOffset.TryParse((string)(data["first_air_date"] ?? data["air_date"]), out var date)) { item.PremiereDate = date; item.ProductionYear = date.Year; }
        item.ProviderIds["Tmdb"] = (string)data["id"];
        return item;
    }
}
public sealed class Shows : Provider<Series, SeriesInfo>, ISeriesMetadataProvider
{
    public override async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SeriesInfo info, CancellationToken ct)
    {
        var folder = Naming.SeriesFolder(info.Path);
        var name = info.IsAutomated && !string.IsNullOrEmpty(folder.name) ? folder.name : info.Name;
        var year = info.Year ?? folder.year;
        var id = IdOf(info.ProviderIds) ?? folder.id;
        if (id != null) return await base.GetSearchResults(info, ct);
        return (await Api.SearchShows(name, year, ct))
        .Select(x => new RemoteSearchResult { Name = MetadataText.Clean((string)x["name"]), OriginalTitle = MetadataText.Clean((string)x["original_name"]), Overview = MetadataText.Clean((string)x["overview"]), ImageUrl = Picture(x["poster_path"]), SearchProviderName = Name, ProviderIds = { ["Tmdb"] = (string)x["id"] } });
    }
    protected override async Task<Series> Load(SeriesInfo info, CancellationToken ct)
    {
        var id = IdOf(info.ProviderIds) ?? Naming.SeriesFolder(info.Path).id ?? (await GetSearchResults(info, ct)).FirstOrDefault()?.ProviderIds["Tmdb"];
        if (id == null) return null;
        var x = await Api.Tmdb($"tv/{id}?language=zh-CN&append_to_response=credits", ct);
        await Api.Localize(id, x, null, ct);
        var item = Read(x);
        item.Genres = x.SelectTokens("genres[*].name").Values<string>().ToArray();
        item.Studios = x.SelectTokens("production_companies[*].name").Values<string>().ToArray();
        var tv = (string)(await Api.Tmdb($"tv/{id}?append_to_response=external_ids", ct))["external_ids"]?["tvdb_id"];
        if (tv != null) item.ProviderIds["Tvdb"] = tv;
        return item;
    }
    public async Task<RemoteSearchResult[]> GetAllEpisodes(SeriesInfo info, CancellationToken ct)
    {
        var id = IdOf(info.ProviderIds);
        if (id == null) return Array.Empty<RemoteSearchResult>();
        try { var rows = await Api.Episodes(id, ct); return rows.Select(x => new RemoteSearchResult { SortParentIndexNumber = Mapping.Placement(x, rows).season, SortIndexNumber = Mapping.Placement(x, rows).number, Name = MetadataText.Clean(x.Title), IndexNumber = x.Number, ParentIndexNumber = x.Season, ProviderIds = { ["Tmdb"] = x.Id }, SearchProviderName = Name, PremiereDate = DateTimeOffset.TryParse(x.Date, out var d) ? d : null }).ToArray(); }
        catch (Exception e) when (!ct.IsCancellationRequested) { Log("分季失败 " + e.GetType().Name); return Array.Empty<RemoteSearchResult>(); }
    }
}
public sealed class Seasons : Provider<Season, SeasonInfo>
{
    protected override async Task<Season> Load(SeasonInfo info, CancellationToken ct)
    {
        var id = IdOf(info.SeriesProviderIds);
        if (id == null) return null;
        var all = await Api.Episodes(id, ct);
        var number = Naming.SeasonNumber(info.Path, info.IndexNumber);
        var rows = all.Where(r => r.Season == number).ToList();
        if (rows.Count == 0) return null;
        var item = new Season { Name = number == 0 ? "特别篇" : $"第 {number} 季", IndexNumber = number };
        var dates = rows.Select(x => x.Date).Where(x => DateTimeOffset.TryParse(x, out _)).OrderBy(x => x).ToList();
        if (dates.Count > 0) { item.PremiereDate = DateTimeOffset.Parse(dates.First()); item.EndDate = DateTimeOffset.Parse(dates.Last()); }
        item.ProviderIds["EmbyBangumi"] = id + "-" + number;
        if (Naming.HasNativeSeason(all, rows[0]))
        {
            var data = await Api.Tmdb($"tv/{id}/season/{rows[0].S}?language=zh-CN", ct);
            await Api.Localize(id, data, null, ct, rows[0].S);
            if (!string.IsNullOrWhiteSpace((string)data["name"])) item.Name = (string)data["name"];
            item.Overview = (string)data["overview"]; item.ProviderIds["Tmdb"] = (string)data["id"];
        }
        return item;
    }
}
public sealed class Episodes : Provider<Episode, EpisodeInfo>
{
    protected override async Task<Episode> Load(EpisodeInfo info, CancellationToken ct)
    {
        var id = IdOf(info.SeriesProviderIds);
        if (id == null)
        {
            var f = Naming.SeriesFolder(info.Path, true);
            if (f.name == "") return null;
            id = f.id ?? (await new Shows().GetSearchResults(new SeriesInfo { Name = f.name, Year = f.year }, ct)).FirstOrDefault()?.ProviderIds["Tmdb"];
        }
        if (id == null) return null;
        var (s, e) = Naming.Parse(info.Path, info.ParentIndexNumber, info.IndexNumber);
        var rowsForItem = await Api.Episodes(id, ct); var r = Naming.Find(rowsForItem, s, e);
        if (r == null) return null;
        var data = await Api.EpisodeDetails(id, r, ct);
        var external = (string)data["external_ids"]?["tvdb_id"];
        if (external != null && r.TvId != null && external != r.TvId) { Log($"TMDB {id} S{s}E{e} TVDB ID 冲突"); return null; }
        await Api.Localize(id, data, r, ct);
        var item = Read(data); item.ParentIndexNumber = s; item.IndexNumber = e;
        (item.SortParentIndexNumber, item.SortIndexNumber) = s == 0 ? Mapping.Placement(r, rowsForItem) : default;
        if ((external ?? r.TvId) != null) item.ProviderIds["Tvdb"] = external ?? r.TvId;
        return item;
    }
}
public sealed class Images : IRemoteImageProvider
{
    public string Name => "EmbyBangumi";
    public bool Supports(BaseItem item) => item is Series or Season or Episode;
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => item is Series
        ? new[] { ImageType.Primary, ImageType.Backdrop, ImageType.Logo, ImageType.Thumb, ImageType.Banner }
        : new[] { ImageType.Primary };
    public Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken ct) => Api.Image(url, ct);
    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, LibraryOptions options, CancellationToken ct)
    {
        var series = item switch { Episode ep => ep.Series, Season season => season.Series, _ => item };
        var id = IdOf(series?.ProviderIds);
        if (id == null) return Array.Empty<RemoteImageInfo>();
        var preferred = item is Episode || options == null ? null : item.GetPreferredImageLanguage(options);
        var path = "tv/" + id;
        int? nativeSeason = null;
        if (item is Episode)
        {
            var (s, e) = Naming.Parse(item.Path, item.ParentIndexNumber, item.IndexNumber);
            var rowsForItem = await Api.Episodes(id, ct); var r = Naming.Find(rowsForItem, s, e);
            if (r == null) return Array.Empty<RemoteImageInfo>();
            path += $"/season/{r.S}/episode/{r.E}";
        }
        else if (item is Season)
        {
            var rows = await Api.Episodes(id, ct);
            var number = Naming.SeasonNumber(item.Path, item.IndexNumber);
            var row = rows.FirstOrDefault(x => x.Season == number);
            if (row == null) return Array.Empty<RemoteImageInfo>();
            if (Naming.HasNativeSeason(rows, row))
            {
                nativeSeason = row.Season;
                path += "/season/" + row.S;
            }
            else
            {
                var posters = await Api.SeasonPosters(id, row.Season, ct);
                if (posters.Count != 0) return OrderAndAdapt(posters, item, Config.IMAGE_LANGUAGES, preferred);
            }
        }
        var data = await Api.Tmdb(path + "/images", ct);
        var extra = item is Series ? await Api.SeriesArtwork(id, ct) : null;
        var images = TmdbImages(data, item, Config.IMAGE_LANGUAGES, preferred, extra);
        if (nativeSeason.HasValue && images.Count == 0)
        {
            var posters = await Api.SeasonPosters(id, nativeSeason.Value, ct);
            if (posters.Count != 0) return OrderAndAdapt(posters, item, Config.IMAGE_LANGUAGES, preferred);
            return TmdbImages(await Api.Tmdb("tv/" + id + "/images", ct), item, Config.IMAGE_LANGUAGES, preferred);
        }
        return images;
    }

    public static string NormalizeLanguage(string language)
    {
        var value = language?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(value) || value is "00" or "und" or "xx") return null;
        var baseLang = value.Split('-', '_')[0];
        return baseLang switch
        {
            "zho" or "chi" => "zh",
            "jpn" => "ja",
            "eng" => "en",
            _ => baseLang
        };
    }

    static int TypeOrder(ImageType type) => type switch
    {
        ImageType.Primary => 0,
        ImageType.Backdrop => 1,
        ImageType.Logo => 2,
        ImageType.Thumb => 3,
        ImageType.Banner => 4,
        _ => 5
    };

    public static List<RemoteImageInfo> OrderAndAdapt(IEnumerable<RemoteImageInfo> source, BaseItem item, string languages, string preferredLanguages = null)
    {
        var seen = new HashSet<(ImageType, string)>();
        var list = new List<RemoteImageInfo>();
        foreach (var image in source ?? Array.Empty<RemoteImageInfo>())
        {
            if (image == null || string.IsNullOrEmpty(image.Url) || !seen.Add((image.Type, image.Url))) continue;
            image.Language = item is Episode ? null : NormalizeLanguage(image.Language);
            list.Add(image);
        }

        if (item is Episode) return list;

        var order = (string.IsNullOrWhiteSpace(languages) ? "zh,ja,en" : languages)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeLanguage)
            .Where(x => x != null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        order.Add(null);

        var images = list.OrderBy(x => TypeOrder(x.Type))
            .ThenBy(x => order.Contains(x.Language) ? order.IndexOf(x.Language) : int.MaxValue)
            .ThenByDescending(x => x.Type == ImageType.Primary ? x.Height : null)
            .ThenByDescending(x => x.CommunityRating)
            .ThenByDescending(x => x.Width)
            .ToList();

        // Emby 4.10 filters auto-downloads to preferred languages, English and untagged images,
        // and ranks preferred > en > untagged. Promote the top image per type when Emby would skip it.
        var preferredList = (preferredLanguages ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeLanguage)
            .Where(x => x != null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var accepted = preferredList.Append("en").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var target = preferredList.FirstOrDefault();
        foreach (var group in images.GroupBy(x => x.Type))
        {
            var first = group.First();
            if (first.Language != null && !accepted.Contains(first.Language))
                first.Language = target;
        }
        return images;
    }

    public static List<RemoteImageInfo> TmdbImages(JObject data, BaseItem item, string languages, string preferredLanguages = null, IEnumerable<RemoteImageInfo> extra = null)
    {
        var list = new List<RemoteImageInfo>();
        void Add(string key, ImageType type)
        {
            foreach (var x in data[key] ?? new JArray())
            {
                var width = (int?)x["width"];
                var height = (int?)x["height"];
                if (key == "posters" && !(height > width)) continue;
                if (type == ImageType.Thumb && !(width > height)) continue;
                var url = Picture(x["file_path"]);
                if (url == null) continue;
                list.Add(new RemoteImageInfo
                {
                    ProviderName = "EmbyBangumi",
                    Url = url,
                    Type = type,
                    Language = (string)x["iso_639_1"],
                    Width = width,
                    Height = height,
                    CommunityRating = (double?)x["vote_average"]
                });
            }
        }

        if (item is Episode) Add("stills", ImageType.Primary);
        else Add("posters", ImageType.Primary);
        if (item is Series)
        {
            Add("backdrops", ImageType.Backdrop);
            Add("logos", ImageType.Logo);
            Add("backdrops", ImageType.Thumb);
        }
        if (extra != null) list.AddRange(extra);
        return OrderAndAdapt(list, item, languages, preferredLanguages);
    }
}
