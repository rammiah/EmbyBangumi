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
    public static (int? season, int? episode) Parse(string path, int? s = null, int? e = null)
    {
        var m = Regex.Match((path ?? "").Split('/', '\\').Last(), @"(?i)(?<![a-z0-9])S(\d{1,4})E(\d{1,6})(?!\d)");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (s, e);
    }
    public static (string name, int? year, string id) SeriesFolder(string path, bool file = false)
    {
        var parts = (path ?? "").Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        int i = parts.Length - (file ? 2 : 1);
        while (i >= 0 && Regex.IsMatch(parts[i], @"(?i)^(?:season[ ._-]*\d+|s\d+|specials?|第[零一二三四五六七八九十\d]+季)$")) i--;
        var name = i < 0 ? "" : parts[i];
        var id = Regex.Match(name, @"(?i)[\[{]tmdb(?:id)?[-= ](\d+)[\]}]");
        var year = Regex.Match(name, @"[（(](\d{4})[）)]");
        return (Regex.Replace(name.Remove(id.Index, id.Length), @"[（(]\d{4}[）)]", "").Trim(), year.Success ? int.Parse(year.Groups[1].Value) : null, id.Success ? id.Groups[1].Value : null);
    }
    public static EpisodeRow Find(List<EpisodeRow> rows, int? s, int? e) => rows.FirstOrDefault(r => r.Season == s && r.Number == e)
        ?? (s == 1 && e > rows.Where(r => r.Season == 1).Select(r => r.Number).DefaultIfEmpty().Max()
            ? rows.FirstOrDefault(r => r.Absolute == e || (r.Absolute == 0 && r.S == 1 && r.E == e)) : null);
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
        var list = (await Api.Tmdb("search/tv?language=" + Uri.EscapeDataString(Config.TMDB_LANGUAGE ?? "zh-CN") + "&query=" + Uri.EscapeDataString(name) + (year.HasValue ? "&first_air_date_year=" + year : ""), ct))["results"];
        return list.OrderByDescending(x => x["origin_country"]?.Any(c => Config.TMDB_COUNTRIES.Split(',').Contains((string)c)) == true)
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
        var rows = all.Where(r => r.Season == info.IndexNumber).ToList();
        if (rows.Count == 0) return null;
        var item = new Season { Name = info.IndexNumber == 0 ? "特别篇" : $"第 {info.IndexNumber} 季", IndexNumber = info.IndexNumber };
        var dates = rows.Select(x => x.Date).Where(x => DateTimeOffset.TryParse(x, out _)).OrderBy(x => x).ToList();
        if (dates.Count > 0) { item.PremiereDate = DateTimeOffset.Parse(dates.First()); item.EndDate = DateTimeOffset.Parse(dates.Last()); }
        item.ProviderIds["EmbyBangumi"] = id + "-" + info.IndexNumber;
        if (all.Count(r => r.S == rows[0].S) == rows.Count && rows.All(x => x.S == rows[0].S))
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
        var data = await Api.Tmdb($"tv/{id}/season/{r.S}/episode/{r.E}?language=zh-CN&append_to_response=external_ids", ct);
        var external = (string)data["external_ids"]?["tvdb_id"];
        if (external != null && r.TvId != null && external != r.TvId) { Log($"TMDB {id} S{s}E{e} TVDB ID 冲突"); return null; }
        await Api.Localize(id, data, r, ct);
        var item = Read(data); item.ParentIndexNumber = s; item.IndexNumber = e;
        (item.SortParentIndexNumber, item.SortIndexNumber) = Mapping.Placement(r, rowsForItem);
        if ((external ?? r.TvId) != null) item.ProviderIds["Tvdb"] = external ?? r.TvId;
        return item;
    }
}
public sealed class Images : IRemoteImageProvider
{
    public string Name => "EmbyBangumi";
    public bool Supports(BaseItem item) => item is Series or Season or Episode;
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => item is Series ? new[] { ImageType.Primary, ImageType.Backdrop, ImageType.Logo } : new[] { ImageType.Primary };
    public Task<HttpResponseInfo> GetImageResponse(string url, CancellationToken ct) => Api.Image(url, ct);
    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, LibraryOptions options, CancellationToken ct)
    {
        var series = item switch { Episode ep => ep.Series, Season season => season.Series, _ => item };
        var id = IdOf(series?.ProviderIds);
        var list = new List<RemoteImageInfo>();
        if (id == null) return list;
        var path = "tv/" + id;
        if (item is Episode)
        {
            var (s, e) = Naming.Parse(item.Path, item.ParentIndexNumber, item.IndexNumber);
            var rowsForItem = await Api.Episodes(id, ct); var r = Naming.Find(rowsForItem, s, e);
            if (r == null) return list;
            path += $"/season/{r.S}/episode/{r.E}";
        }
        else if (item is Season)
        {
            var rows = await Api.Episodes(id, ct);
            var row = rows.FirstOrDefault(x => x.Season == item.IndexNumber);
            if (row == null) return list;
            if (rows.All(x => (x.S == row.S) == (x.Season == row.Season))) path += "/season/" + row.S;
            else
            {
                var posters = await Api.SeasonPosters(id, row.Season, ct);
                if (posters.Count != 0) return posters;
            }
        }
        var data = await Api.Tmdb(path + "/images", ct);
        if (item is Season && path.Contains("/season/") && data["posters"]?.Any() != true)
        {
            var posters = await Api.SeasonPosters(id, item.IndexNumber.Value, ct);
            if (posters.Count != 0) return posters;
            data = await Api.Tmdb("tv/" + id + "/images", ct);
        }
        foreach (var key in new[] { "posters", "stills", "backdrops", "logos" })
        {
            if (item is Season && key != "posters") continue;
            foreach (var x in data[key] ?? new JArray()) list.Add(new RemoteImageInfo { ProviderName = Name, Url = Picture(x["file_path"]), Language = (string)x["iso_639_1"], Width = (int?)x["width"], Height = (int?)x["height"], CommunityRating = (double?)x["vote_average"], Type = key == "logos" ? ImageType.Logo : key == "backdrops" ? ImageType.Backdrop : ImageType.Primary });
        }
        var order = Config.IMAGE_LANGUAGES.Split(',').Concat(new string[] { null }).ToList();
        return list.OrderBy(x => order.Contains(x.Language) ? order.IndexOf(x.Language) : 999).ThenByDescending(x => x.CommunityRating).ThenByDescending(x => x.Width);
    }
}
