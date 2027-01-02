using EmbyBangumi;
using MediaBrowser.Controller.Entities.TV;
using Xunit;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Text;

public class Tests
{
    static Store Temp() => new Store(Path.GetTempFileName());
    [Theory]
    [InlineData("/动画/租借女友 (2020)/S01/")]
    [InlineData("/动画/租借女友 (2020)/Season 01/")]
    [InlineData("/动画/租借女友 (2020)/")]
    public void FileName(string dir)
    {
        var file = dir + "[S01E37][LoliHouse] Kanojo, Okarishimasu - 37 [WebRip 1080p HEVC-10bit AAC SRTx2].mkv";
        Assert.Equal((1, 37), Naming.Parse(file, 8, 9));
        Assert.Equal(("租借女友", 2020, null), Naming.SeriesFolder(file, true));
        Assert.Equal((0, 2), Naming.Parse("[S00E02] anime - 90.mkv"));
    }
    [Theory]
    [InlineData("/动画/突击莉莉 (2020)/S00", 0)]
    [InlineData(@"C:\动画\突击莉莉 (2020)\Season 00\", 0)]
    [InlineData("/动画/突击莉莉 (2020)/特别篇/", 0)]
    [InlineData("/动画/突击莉莉 (2020)/S01", 1)]
    [InlineData("/动画/突击莉莉 (2020)/Extras00", 1)]
    public void HonorsSpecialFolderDespiteStaleSeasonMetadata(string folder, int expected)
    {
        Assert.Equal(expected, Naming.SeasonNumber(folder, 1));
        Assert.Equal((expected, 13), Naming.Parse(folder + "/Fruits [13].mkv", 1, 13));
        Assert.Equal((0, 13), Naming.Parse(folder + "/[S00E13] Fruits [13].mkv", 1, 1));
    }

    [Fact]
    public void MatchesSpecialDespiteReleaseNumberAndDifferentAirDates()
    {
        var file = "/动画/妖狐×僕SS (2012) [tmdbid=45282]/特别篇/特别篇 - [S00E01][VCB-Studio] Inu x Boku SS [13][Ma10p_1080p][x265_flac].mkv";
        Assert.Equal(("妖狐×僕SS", 2012, "45282"), Naming.SeriesFolder(file, true));
        var (season, episode) = Naming.Parse(file, 1, 13);
        Assert.Equal((0, 1), (season, episode));
        var special = new EpisodeRow { S = 0, E = 1, Date = "2012-09-30", Title = "御狐神くん変化／スイッチ／おままごと" };
        var official = new EpisodeRow { S = 0, E = 1, Date = "2012-09-26", Title = "第13話　「御狐神くん変化」「スイッチ」「おままごと」", Id = "4289838" };
        var rows = Mapping.Match([special], [official]);
        Assert.Same(special, Naming.Find(rows, season, episode));
        Assert.Equal("4289838", special.TvId);
        Assert.Null(Naming.Find(rows, 1, 13));
    }

    [Theory]
    [InlineData("other", false)]
    [InlineData(null, true)]
    public void RejectsConflictingOrAmbiguousSpecialTitles(string tvId, bool duplicate)
    {
        var special = new EpisodeRow { S = 0, E = 1, Title = "前編／後編", TvId = tvId };
        var tv = new List<EpisodeRow> { new() { S = 0, E = 1, Title = "第13話「前編」「後編」", Id = "1" } };
        if (duplicate) tv.Add(new EpisodeRow { S = 0, E = 2, Title = "第14話「前編」「後編」", Id = "2" });
        var row = Assert.Single(Mapping.Match([special], tv));
        Assert.Equal((0, 1), (row.Season, row.Number));
        Assert.Equal(tvId, row.TvId);
    }

    static List<EpisodeRow> Rows() => Enumerable.Range(1, 85).Select(i => new EpisodeRow { S = 1, E = i, Type = i is 25 or 50 or 66 or 85 ? "finale" : i == 38 ? "mid_season" : "standard", Id = i.ToString(), TvId = i.ToString() }).ToList();
    [Fact]
    public void AbsoluteNumbering()
    {
        var rows = Mapping.Split(new[] {
            new EpisodeRow { S=1,E=1,Absolute=1 },
            new EpisodeRow { S=2,E=1,Absolute=2 }
        });
        Assert.Equal(2, Naming.Find(rows, 1, 2).S);
        Assert.Null(Naming.Find(rows, 0, 2));
        Assert.Null(Naming.Find(rows, 2, 2));
    }
    [Fact]
    public void ReZero()
    {
        var rows = Mapping.Split(Rows());
        Assert.Equal(new[] { 25, 25, 16, 19 }, rows.GroupBy(x => x.Season).Select(x => x.Count()));
        Assert.Equal(26, Naming.Find(rows, 2, 1).E);
        Assert.Equal(51, Naming.Find(rows, 3, 1).E);
        Assert.Equal(67, Naming.Find(rows, 4, 1).E);
        Assert.Equal(37, Naming.Find(rows, 1, 37).E);
        var tv = rows.Select(x => new EpisodeRow { S = x.Season, E = x.Number, Id = x.Id }).ToList();
        tv.RemoveAt(8);
        var mapped = Mapping.Match(Rows(), tv);
        Assert.Equal(84, mapped.Count);
        Assert.Null(Naming.Find(mapped, 1, 9));
        Assert.Equal(26, Naming.Find(mapped, 2, 1).E);
    }
    [Fact]
    public void Specials()
    {
        var s = new EpisodeRow { S = 0, E = 4, Date = "2020-01-02" };
        var all = Mapping.Split(new[] { s, new EpisodeRow { S = 1, E = 1, Type = "finale", Date = "2020-01-01" }, new EpisodeRow { S = 2, E = 1, Date = "2020-01-03" } });
        Assert.Equal((0, 4), Mapping.Placement(s, all));
        s.Date = "2020-01-03";
        Assert.Equal((0, 4), Mapping.Placement(s, all));
        s.BeforeSeason = 1; s.BeforeEpisode = 3;
        Assert.Equal((0, 4), Mapping.Placement(s, all));
        s.BeforeSeason = null; s.AfterSeason = 1;
        Assert.Equal((0, 4), Mapping.Placement(s, all));
        Assert.Equal(0, s.Season);
    }
    class Fake(Func<HttpRequestMessage, Task<string>> f) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => new(HttpStatusCode.OK) { Content = new StringContent(await f(req), Encoding.UTF8, "application/json") };
    }
    static Settings Ai() => new() { DASHSCOPE_BASE_URL = "https://example.org/v1", DASHSCOPE_API_KEY = "key", TRANSLATION_ENABLED = true, TERMINOLOGY_ENABLED = true };
    [Fact]
    public async Task SharedModels()
    {
        int count = 0;
        var db = Temp();
        var handler = new Fake(async req =>
        {
            Assert.Equal("key", req.Headers.Authorization.Parameter);
            var input = JObject.Parse(await req.Content.ReadAsStringAsync());
            count++;
            if ((string)input["model"] == "qwen-plus")
                return JObject.FromObject(new { choices = new[] { new { message = new { content = "{\"terms\":[{\"source\":\"レム\",\"target\":\"蕾姆\",\"language\":\"ja\"}]}" } } } }).ToString();
            Assert.Equal("qwen-mt-flash", (string)input["model"]);
            Assert.Equal("蕾姆", (string)input["translation_options"]["terms"][0]["target"]);
            Assert.Single(input["messages"]);
            return "{choices:[{message:{content:'蕾姆'}}]}";
        });
        var api = new Client(Ai(), db, new HttpClient(handler));
        await Task.WhenAll(Enumerable.Range(1, 5).Select(_ => api.Extract("1", new[] { "レム" }, default)));
        for (int i = 0; i < 2; i++) Assert.Equal("蕾姆", await api.Translate("1", "レム", "ja", default));
        Assert.Equal(2, count);
        Assert.Empty(db.List(Store.Terms, "2"));
        await api.Localize("1", new JObject { { "name", "标题" }, { "overview", "简介" } }, null, default);
        Assert.Equal(2, count);
    }
    [Fact]
    public async Task TvdbOutage()
    {
        var settings = new Settings { TMDB_API_KEY = "key", TVDB_API_KEY = "bad" };
        var api = new Client(settings, Temp(), new HttpClient(new Fake(req => Task.FromResult(req.RequestUri.Host == "api4.thetvdb.com" ? "{}" : "{seasons:[],external_ids:{tvdb_id:12}}"))));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => api.Episodes("1", default));
    }
    [Fact]
    public void Dev()
    {
        var path = Path.GetTempFileName(); File.WriteAllText(path, "TMDB_API_KEY=local\nCACHE_TTL_HOURS=8");
        Assert.Equal(8, Settings.Dev(path).CACHE_TTL_HOURS);
    }

    [Fact]
    public async Task Fallback()
    {
        var cfg = Ai(); cfg.TMDB_API_KEY = "key";
        var client = new Client(cfg, Temp(), new HttpClient(new Fake(req =>
        {
            if (req.Method == HttpMethod.Post) throw new HttpRequestException();
            return Task.FromResult(req.RequestUri.Query.Contains("ja-JP") ? "{name:'名前',overview:'説明'}" : "{seasons:[]}");
        })));
        var item = new JObject { { "name", "已有中文" } };
        await client.Localize("1", item, null, default);
        Assert.Equal("已有中文", (string)item["name"]);
        Assert.Equal("説明", (string)item["overview"]);
    }
    [Fact]
    public void ClearsStaleSeasonOnePlacementWhenEmbyImportsStandaloneSpecial()
    {
        var row = Assert.Single(Mapping.Match([new() { S = 0, E = 1 }], []));
        var placement = Mapping.Placement(row, [row]);
        var item = new Episode { ParentIndexNumber = 0, IndexNumber = 1, SortParentIndexNumber = 1, SortIndexNumber = 10001 };
        item.ImportSpecialEpisodeNumbers(new SpecialEpisodeNumbers
        {
            SortParentIndexNumber = placement.season,
            SortIndexNumber = placement.number
        }, new LegacySpecialEpisodeNumbers());
        Assert.Null(item.SortParentIndexNumber);
        Assert.Null(item.SortIndexNumber);
        Assert.Equal(0, item.ParentIndexNumber);
        Assert.Equal(1, item.IndexNumber);
    }

    [Fact]
    public void KeepsTmdbOnlySpecialsOutOfRegularSeasonsAcrossAirDates()
    {
        var rows = Mapping.Match([
            new() { S = 1, E = 1, Date = "2021-01-01" },
            new() { S = 2, E = 1, Date = "2021-02-01" },
            new() { S = 0, E = 1, Date = "2021-01-01" },
            new() { S = 0, E = 2, Date = "2021-01-20" }
        ], [
            new() { S = 1, E = 1, Date = "2021-01-01", Id = "1" },
            new() { S = 2, E = 1, Date = "2021-02-01", Id = "2" }
        ]);
        Assert.Equal(4, rows.Count);
        Assert.All(rows.Where(x => x.Season == 0), x => Assert.Equal((0, x.Number), Mapping.Placement(x, rows)));
        Assert.Equal("1", Naming.Find(rows, 1, 1).TvId);
        Assert.Equal("2", Naming.Find(rows, 2, 1).TvId);
    }

    [Fact]
    public void KeepsTmdbSpecialNumberingAndDisablesAutoPlacementWhenSpecialsDiverge()
    {
        var rows = Mapping.Match([
            new() { S = 1, E = 1, Date = "2013-04-07", Id = "101" },
            new() { S = 0, E = 1, Title = "A", Date = "2013-07-17", Id = "201" },
            new() { S = 0, E = 2, Title = "B", Date = "2013-08-21", Id = "202" },
            new() { S = 0, E = 3, Title = "C", Date = "2014-04-09", Id = "203" },
            new() { S = 0, E = 4, Title = "E", Date = "2021-12-15", Id = "204" }
        ], [
            new() { S = 1, E = 1, Date = "2013-04-07", Id = "10" },
            new() { S = 0, E = 1, Title = "C", Date = "2014-04-09", Id = "1", BeforeSeason = 1, BeforeEpisode = 3 },
            new() { S = 0, E = 2, Title = "D", Date = "2014-11-22", Id = "2" }
        ]);
        Assert.Equal(5, rows.Count);
        Assert.Equal("A", Naming.Find(rows, 0, 1).Title);
        Assert.Null(Naming.Find(rows, 0, 1).TvId);
        Assert.Equal("B", Naming.Find(rows, 0, 2).Title);
        Assert.Equal("C", Naming.Find(rows, 0, 3).Title);
        Assert.Equal("1", Naming.Find(rows, 0, 3).TvId);
        Assert.Equal("E", Naming.Find(rows, 0, 4).Title);
        Assert.Null(Naming.Find(rows, 0, 4).TvId);

        var matchedSpecial = Naming.Find(rows, 0, 3);
        var placement = Mapping.Placement(matchedSpecial, rows);
        Assert.Equal((0, 3), placement);
        var item = new Episode { ParentIndexNumber = 0, IndexNumber = 3, SortParentIndexNumber = 1, SortIndexNumber = 3 };
        item.ImportSpecialEpisodeNumbers(new SpecialEpisodeNumbers
        {
            SortParentIndexNumber = placement.season,
            SortIndexNumber = placement.number
        }, new LegacySpecialEpisodeNumbers());
        Assert.Null(item.SortParentIndexNumber);
        Assert.Null(item.SortIndexNumber);
    }

    [Fact]
    public void KeepsTmdbSpecialSlotWhenAbsoluteSpecialCollides()
    {
        var tmdbSpecial = new EpisodeRow { S = 0, E = 1, Date = "2026-01-01", Id = "10" };
        var regular = new EpisodeRow { S = 1, E = 12, Absolute = 12, Date = "2026-07-13", Runtime = 90, Id = "12" };
        var tvSpecial = new EpisodeRow { S = 0, E = 1, Date = "2026-07-10", Runtime = 89, Id = "99" };
        var matched = Mapping.Match([tmdbSpecial, regular], [tvSpecial]);
        var candidates = Mapping.SpecialCandidates([tmdbSpecial, regular], [tvSpecial], matched);
        Mapping.MatchAbsoluteSpecials(candidates, [new() { S = 1, E = 12, Id = "99" }], matched);
        Assert.Same(tmdbSpecial, Naming.Find(matched, 0, 1));
        Assert.Same(regular, Naming.Find(matched, 1, 12));
        Assert.Equal("99", regular.TvId);
    }

    [Fact]
    public async Task KeepsAdditionalTmdbSpecialsInTheirOwnSeasonAndReusesMapping()
    {
        var db = Temp();
        db.Put(Store.Map, "v6:official:94541", "[{S:0,E:14,Season:0,Number:1}]");
        var settings = new Settings { TMDB_API_KEY = "key", TVDB_API_KEY = "key" };
        var calls = 0;
        var api = new Client(settings, db, new HttpClient(new Fake(req =>
        {
            Interlocked.Increment(ref calls);
            var path = req.RequestUri.AbsolutePath;
            return Task.FromResult(path switch
            {
                "/3/tv/94541" => "{seasons:[{season_number:0},{season_number:1}],external_ids:{tvdb_id:371097}}",
                "/3/tv/94541/season/0" => new JObject
                {
                    ["episodes"] = JArray.FromObject(Enumerable.Range(1, 14).Select(i => new
                    {
                        season_number = 0,
                        episode_number = i,
                        id = i,
                        name = i == 14 ? "特番～ラムネ～" : $"Fruits {i}",
                        air_date = i == 14 ? "2020-11-13" : new DateTime(2021, 7, 20).AddDays(14 * (i - 1)).ToString("yyyy-MM-dd")
                    }))
                }.ToString(),
                "/3/tv/94541/season/1" => "{episodes:[{season_number:1,episode_number:12,id:99,air_date:'2020-12-25'}]}",
                "/v4/login" => "{data:{token:'test'}}",
                "/v4/series/371097/episodes/official" => """
                    {data:{episodes:[
                        {seasonNumber:0,number:1,id:9165972,name:'特番「～ラムネ～」',aired:'2021-04-06'},
                        {seasonNumber:1,number:12,id:8075676,aired:'2020-12-25'}
                    ]}}
                    """,
                "/3/tv/94541/season/0/episode/13" => "{name:'橘子',still_path:'/orange.jpg',external_ids:{tvdb_id:null}}",
                _ when path.StartsWith("/3/tv/94541/season/0/episode/") => "{external_ids:{tvdb_id:null}}",
                _ => throw new InvalidOperationException(path)
            });
        })));

        var rows = await api.Episodes("94541", default);
        Assert.Equal(15, rows.Count);
        var initialCalls = calls;
        var cached = await api.Episodes("94541", default);
        for (int i = 1; i <= 13; i++)
        {
            var row = Naming.Find(cached, 0, i);
            Assert.Equal((0, i), (row.S, row.E));
            Assert.Null(row.TvId);
            Assert.Equal((0, i), Mapping.Placement(row, cached));
        }
        Assert.Equal("9165972", Naming.Find(cached, 0, 14).TvId);
        Assert.Equal("8075676", Naming.Find(cached, 1, 12).TvId);
        Assert.Null(Naming.Find(cached, 1, 13));
        Assert.True(Naming.HasNativeSeason(cached, Naming.Find(cached, 0, 1)));
        var details = await api.EpisodeDetails("94541", Naming.Find(cached, 0, 13), default);
        Assert.Equal("/orange.jpg", (string)details["still_path"]);
        Assert.Equal(initialCalls, calls);
    }

    [Fact]
    public async Task ResolvesCloudyBeachThroughAbsoluteOrderAndReusesMapping()
    {
        var db = Temp();
        db.Put(Store.Map, "v4:official:263330", "[]");
        var calls = new List<string>();
        var cfg = new Settings { TMDB_API_KEY = "key", TVDB_API_KEY = "key" };
        var api = new Client(cfg, db, new HttpClient(new Fake(req =>
        {
            var path = req.RequestUri.AbsolutePath;
            calls.Add(path);
            return Task.FromResult(path switch
            {
                "/3/tv/263330" => "{seasons:[{season_number:1}],external_ids:{tvdb_id:453992}}",
                "/3/tv/263330/season/1" => new JObject
                {
                    ["episodes"] = JArray.FromObject(Enumerable.Range(1, 12).Select(i => new
                    {
                        season_number = 1,
                        episode_number = i,
                        id = i == 12 ? 7555258 : i,
                        air_date = i == 12 ? "2026-07-13" : $"2026-03-{i + 7:00}",
                        runtime = i == 12 ? 90 : 24
                    }))
                }.ToString(),
                "/3/tv/263330/season/1/episode/12" => "{name:'L-O---E',external_ids:{tvdb_id:null}}",
                "/v4/login" => "{data:{token:'test'}}",
                "/v4/series/453992/episodes/official" => new JObject
                {
                    ["data"] = new JObject
                    {
                        ["episodes"] = JArray.FromObject(Enumerable.Range(1, 12).Select(i => new
                        {
                            seasonNumber = i == 12 ? 0 : 1,
                            number = i == 12 ? 1 : i,
                            id = i == 12 ? 11701816 : i,
                            aired = i == 12 ? "2026-07-10" : $"2026-03-{i + 7:00}",
                            runtime = i == 12 ? 89 : 24
                        }))
                    }
                }.ToString(),
                "/v4/series/453992/episodes/absolute" => "{data:{episodes:[{seasonNumber:1,number:12,id:11701816}]}}",
                _ => throw new InvalidOperationException(path)
            });
        })));
        var rows = await api.Episodes("263330", default);
        Assert.Equal(12, rows.Count);
        var row = Naming.Find(rows, 1, 12);
        Assert.Same(row, Naming.Find(rows, 0, 1));
        Assert.Equal((1, 12, "7555258", "11701816"), (row.S, row.E, row.Id, row.TvId));
        Assert.Equal((0, 1), Mapping.Placement(row, rows));
        Assert.True(Naming.HasNativeSeason(rows, Naming.Find(rows, 1, 1)));
        Assert.False(Naming.HasNativeSeason(rows, row));
        Assert.Equal("L-O---E", (string)(await api.EpisodeDetails("263330", row, default))["name"]);
        var cached = await api.Episodes("263330", default);
        Assert.Equal("11701816", Naming.Find(cached, 1, 12).TvId);
        Assert.Equal(6, calls.Count);
    }

    [Theory]
    [InlineData("2026-07-10", 89, null, 1, true)]
    [InlineData("2026-07-09", 89, null, 1, false)]
    [InlineData(null, 89, null, 1, false)]
    [InlineData("2026-07-10", 24, null, 1, false)]
    [InlineData("2026-07-10", 89, "different", 1, false)]
    [InlineData("2026-07-10", 89, null, 0, false)]
    [InlineData("2026-07-10", 89, null, 2, false)]
    public void RequiresConsistentDatesAndUniqueAbsoluteSlot(string aired, int runtime, string id, int slots, bool expected)
    {
        var source = new EpisodeRow { S = 2, E = 3, Absolute = 15, Date = "2026-07-13", Runtime = 90, TvId = id };
        var special = new EpisodeRow { S = 0, E = 1, Id = "9", Date = aired, Runtime = runtime };
        var matched = new List<EpisodeRow>();
        var candidates = Mapping.SpecialCandidates([source], [special], matched);
        var absolute = Enumerable.Range(0, slots).Select(i => new EpisodeRow { S = 1, E = 15, Id = (9 + i).ToString() }).ToList();
        Mapping.MatchAbsoluteSpecials(candidates, absolute, matched);
        Assert.Equal(expected, Naming.Find(matched, 2, 3) == source);
    }

    [Fact]
    public void DoesNotCrossRegularAirDatesOrReuseSameDaySpecials()
    {
        var regular = new EpisodeRow { S = 1, E = 1, Absolute = 1, Date = "2026-07-11" };
        var source = new EpisodeRow { S = 1, E = 2, Absolute = 2, Date = "2026-07-13" };
        var special = new EpisodeRow { S = 0, E = 1, Id = "9", Date = "2026-07-10" };
        Assert.Empty(Mapping.SpecialCandidates([source, regular], [special], [regular]));
        special.Date = source.Date;
        var native = new EpisodeRow { S = 0, E = 3, Date = source.Date };
        var matched = Mapping.Match([native, source], [special]);
        Assert.Same(native, Assert.Single(matched));
        Assert.Empty(Mapping.SpecialCandidates([native, source], [special], matched));
    }

    [Fact]
    public async Task PagedMapping()
    {
        int calls = 0;
        var cfg = new Settings { TMDB_API_KEY = "key", TVDB_API_KEY = "key" };
        var api = new Client(cfg, Temp(), new HttpClient(new Fake(req =>
        {
            calls++;
            var url = req.RequestUri;
            if (url.AbsolutePath.EndsWith("login")) return Task.FromResult("{data:{token:'test'}}");
            if (url.Host.Contains("thetvdb"))
            {
                Assert.Equal("test", req.Headers.Authorization.Parameter);
                return Task.FromResult(url.Query == "?page=0" ?
                    "{links:{next:'page1'},data:{episodes:[{id:11,seasonNumber:1,number:1,aired:'2020-01-01'}]}}" :
                    "{links:{next:null},data:{episodes:[{id:12,seasonNumber:2,number:1,aired:'2021-01-01'}]}}");
            }
            return Task.FromResult(url.AbsolutePath.Contains("/season/") ?
                "{episodes:[{id:1,episode_number:1,season_number:1,air_date:'2020-01-01'},{id:2,episode_number:2,season_number:1,air_date:'2021-01-01'}]}" :
                "{seasons:[{season_number:1}],external_ids:{tvdb_id:42}}");
        })));
        var rows = await api.Episodes("5", default);
        Assert.Equal("12", Naming.Find(rows, 2, 1).TvId);
        Assert.Equal(2, Naming.Find(await api.Episodes("5", default), 2, 1).E);
        Assert.Equal(5, calls);
    }
    [Fact]
    public void ListsOnlySeriesWithTermsOrPendingSuggestions()
    {
        var db = Temp();
        db.Put(Store.Terms, "0", "[{}]");
        db.Put(Store.Terms, "1", "[]");
        db.Put(Store.Terms, "2", "[{},{}]");
        db.Put(Store.Meta, "tv/2?language=zh-CN&append_to_response=credits", "{name:'作品'}");
        db.Put(Store.Conflict, "3", "[{}]");
        var shows = db.TermShows();
        Assert.Equal(2, shows.Count);
        Assert.Equal("作品", (string)shows[0]["name"]);
        Assert.Equal(2, (int)shows[0]["count"]);
        Assert.Equal("3", (string)shows[1]["id"]);
        Assert.Equal(1, (int)shows[1]["pending"]);
    }

    [Fact]
    public async Task SearchesShowsByEncodedNameAndPrefersConfiguredCountries()
    {
        var cfg = new Settings { TMDB_API_KEY = "test", TMDB_COUNTRIES = "JP", TMDB_LANGUAGE = "zh-CN" };
        var api = new Client(cfg, Temp(), new HttpClient(new Fake(req =>
        {
            Assert.Contains("search/tv?language=zh-CN&query=A%26B%20%23", req.RequestUri.AbsoluteUri);
            return Task.FromResult("{results:[{id:1,origin_country:['US']},{id:2,origin_country:['JP']}]}");
        })));
        var results = await api.SearchShows(" A&B # ", null, default);
        Assert.Equal(new[] { 2, 1 }, results.Select(x => (int)x["id"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrefersSeriesTermsAndOnlyFlagsLocalConflicts(bool localManual)
    {
        var db = Temp();
        if (localManual) db.Put(Store.Terms, "2", "[{language:'ja',source:'レム',target:'作品',manual:true}]");
        db.Put(Store.Terms, "0", "[{language:'ja',source:'レム',target:'人工',manual:true}]");
        var api = new Client(Ai(), db, new HttpClient(new Fake(async req =>
        {
            var input = JObject.Parse(await req.Content.ReadAsStringAsync());
            if ((string)input["model"] == "qwen-plus")
                return JObject.FromObject(new { choices = new[] { new { message = new { content = "{terms:[{source:'レム',target:'自动',language:'ja'}]}" } } } }).ToString();
            var term = Assert.Single(input["translation_options"]["terms"]);
            return "{choices:[{message:{content:'" + term["target"] + "'}}]}";
        })));
        await api.Extract("2", new[] { "レム" }, default);
        Assert.Equal(localManual ? 1 : 0, db.List(Store.Conflict, "2").Count);
        Assert.Equal(localManual ? "作品" : "自动", await api.Translate("2", "レム", "ja", default));
        Assert.Equal("人工", await api.Translate("3", "レム", "ja", default));
    }

    [Theory]
    [InlineData("　　和也解除了误会。\r\n　　就这样，某一天，\n　　“这么说来，和也”　", "和也解除了误会。就这样，某一天，“这么说来，和也”")]
    [InlineData("\uFEFF　A new\n  episode<br />of Re:Zero&nbsp;", "A new episode of Re:Zero")]
    [InlineData("　　第一段。　　第二段。", "第一段。第二段。")]
    public void TextCleanup(string input, string expected) => Assert.Equal(expected, MetadataText.Clean(input));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Posters(bool tvdb, bool fanart)
    {
        var cfg = new Settings { TMDB_API_KEY = "tm", TVDB_API_KEY = tvdb ? "tv" : "", FANART_API_KEY = fanart ? "fan" : "" };
        var calls = new List<string>();
        var api = new Client(cfg, Temp(), new HttpClient(new Fake(req =>
        {
            var url = req.RequestUri;
            calls.Add(url.AbsolutePath);
            return Task.FromResult(url.AbsolutePath switch
            {
                "/3/tv/65942" => "{external_ids:{tvdb_id:123}}",
                "/v4/login" => "{data:{token:'token'}}",
                "/v4/series/123/extended" => "{data:{seasons:[{number:2,type:{type:'dvd'},id:22},{number:2,type:{type:'official'},id:23}]}}",
                "/v4/seasons/23/extended" => "{data:{artwork:[{width:600,height:900,language:'jpn',image:'https://artworks.thetvdb.com/banners/j.jpg'},{width:900,height:200,image:'https://artworks.thetvdb.com/banners/banner.jpg'}]}}",
                "/v3/tv/123" when req.Headers.GetValues("api-key").Single() == "fan" => "{seasonposter:[{season:'1',lang:'zh',url:'https://assets.fanart.tv/wrong.jpg'},{season:'2',lang:'zh',url:'https://assets.fanart.tv/right.jpg'}]}",
                _ => throw new InvalidOperationException()
            });
        })));
        var posters = await api.SeasonPosters("65942", 2, default);
        Assert.Equal((tvdb ? 1 : 0) + (fanart ? 1 : 0), posters.Count);
        if (fanart) Assert.Equal("https://assets.fanart.tv/right.jpg", posters[0].Url);
        if (tvdb) Assert.Equal("ja", posters.Last().Language);
        if (!tvdb) Assert.DoesNotContain("/v4/login", calls);
        int count = calls.Count;
        await api.SeasonPosters("65942", 2, default);
        Assert.Equal(count, calls.Count);
    }

    [Theory]
    [InlineData("チェンソーマン", "チェンソーマン", "电锯人", true)]
    [InlineData("呪術廻戦", "呪術廻戦", "咒术回战", true)]
    [InlineData("Tomb Raider King", "도굴왕", "盜墓王", false)]
    public async Task ResolvesNonChineseSeriesTitleFromAlternativeTitles(string name, string original, string expected, bool hasCn)
    {
        int calls = 0;
        var cfg = new Settings { TMDB_API_KEY = "tm" };
        var api = new Client(cfg, Temp(), new HttpClient(new Fake(req =>
        {
            calls++;
            Assert.Equal("/3/tv/114410/alternative_titles", req.RequestUri.AbsolutePath);
            var results = new JArray(
                new JObject { ["iso_3166_1"] = "JP", ["title"] = "俺妹", ["type"] = "" },
                new JObject { ["iso_3166_1"] = "CN", ["title"] = "CSM", ["type"] = "" },
                new JObject { ["iso_3166_1"] = "TW", ["title"] = hasCn ? "鏈鋸人" : expected, ["type"] = "" });
            if (hasCn)
            {
                results.Add(new JObject { ["iso_3166_1"] = "CN", ["title"] = "简称版", ["type"] = "abbreviation" });
                results.Add(new JObject { ["iso_3166_1"] = "CN", ["title"] = expected, ["type"] = "" });
            }
            return Task.FromResult(new JObject { ["results"] = results }.ToString());
        })));
        var first = new JObject { ["name"] = name, ["original_name"] = original, ["overview"] = "已有中文简介" };
        await api.Localize("114410", first, null, default);
        Assert.Equal(expected, (string)first["name"]);
        Assert.Equal(1, calls);

        var second = new JObject { ["name"] = name, ["original_name"] = original, ["overview"] = "已有中文简介" };
        await api.Localize("114410", second, null, default);
        Assert.Equal(expected, (string)second["name"]);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("ReLIFE", "ReLIFE")]
    [InlineData("Rewrite", "Rewrite")]
    [InlineData("One Room", "One Room")]
    [InlineData("relife", "ReLIFE")]
    public async Task KeepsMatchingEnglishSeriesTitlesUntouched(string name, string original)
    {
        var cfg = Ai();
        cfg.TMDB_API_KEY = "tm";
        var api = new Client(cfg, Temp(), new HttpClient(new Fake(_ => throw new InvalidOperationException())));
        var show = new JObject { ["name"] = name, ["original_name"] = original, ["overview"] = "已有中文简介" };
        await api.Localize("66941", show, null, default);
        Assert.Equal(name, (string)show["name"]);
    }

    [Fact]
    public async Task TranslatesSeriesTitleWhenNoChineseAlternativeTitleExists()
    {
        var cfg = Ai();
        cfg.TERMINOLOGY_ENABLED = false;
        cfg.TMDB_API_KEY = "tm";
        var api = new Client(cfg, Temp(), new HttpClient(new Fake(req => Task.FromResult(
            req.Method == HttpMethod.Post ? "{choices:[{message:{content:'新番译名'}}]}" :
            req.RequestUri.AbsolutePath.EndsWith("/alternative_titles") ? "{results:[]}" :
            "{name:'新番タイトル'}"))));
        var show = new JObject { ["name"] = "新番タイトル", ["original_name"] = "新番タイトル", ["overview"] = "已有中文简介" };
        await api.Localize("999", show, null, default);
        Assert.Equal("新番译名", (string)show["name"]);
    }
}
