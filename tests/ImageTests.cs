using System.Net;
using EmbyBangumi;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Newtonsoft.Json.Linq;
using Xunit;

public class ImageTests
{
    static RemoteImageInfo SimulateEmbyAutoPick(IEnumerable<RemoteImageInfo> images, ImageType type, string preferred)
    {
        var pref = (preferred ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(Images.NormalizeLanguage)
            .Where(x => x != null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return images.Where(x => x.Type == type)
            .Where(x => string.IsNullOrEmpty(x.Language) || x.Language == "en" || pref.Contains(x.Language))
            .OrderBy(x => !string.IsNullOrEmpty(x.Language) && pref.Contains(x.Language) ? 0 : x.Language == "en" ? 1 : 2)
            .ThenByDescending(x => x.CommunityRating ?? 0)
            .ThenByDescending(x => x.Width ?? 0)
            .FirstOrDefault();
    }

    [Fact]
    public void PrefersLargePortraitPostersAndKeepsBackdropsAndThumbsSeparate()
    {
        var data = JObject.Parse("""
            {
              posters: [
                {file_path:'/wide.jpg',width:1920,height:1080,iso_639_1:'zh'},
                {file_path:'/small.jpg',width:900,height:1350,iso_639_1:'ja',vote_average:8},
                {file_path:'/large.jpg',width:1064,height:1596,iso_639_1:'ja',vote_average:3.334}
              ],
              backdrops: [{file_path:'/background.jpg',width:1920,height:1080,iso_639_1:'zh'}],
              stills: [{file_path:'/still.jpg',width:1280,height:720}]
            }
            """);
        var series = Images.TmdbImages(data, new Series(), "zh,ja,en");
        Assert.Equal(4, series.Count);
        Assert.Equal("https://image.tmdb.org/t/p/original/large.jpg", series[0].Url);
        Assert.Equal(ImageType.Primary, series[0].Type);
        Assert.Equal(ImageType.Backdrop, series[2].Type);
        Assert.Equal(ImageType.Thumb, series[3].Type);
        var season = Images.TmdbImages(data, new Season(), "zh,ja,en");
        Assert.Equal(2, season.Count);
        Assert.All(season, image => Assert.True(image.Height > image.Width));
        var still = Assert.Single(Images.TmdbImages(data, new Episode(), "zh,ja,en"));
        Assert.EndsWith("/still.jpg", still.Url);
    }

    [Theory]
    [InlineData("zh-CN", "zh")]
    [InlineData("zh-CN,ja", "ja")]
    [InlineData("ja-JP", "ja")]
    [InlineData("", null)]
    public void KeepsSeriesPosterAvailableAfterEmbyLanguageFiltering(string preferred, string expectedLanguage)
    {
        var data = JObject.Parse("""
            {
              posters: [
                {file_path:'/small.jpg',width:900,height:1350,iso_639_1:'ja'},
                {file_path:'/large.jpg',width:1064,height:1596,iso_639_1:'ja'}
              ],
              backdrops: [{file_path:'/fanart.jpg',width:1920,height:1080}]
            }
            """);
        var images = Images.TmdbImages(data, new Series(), "zh,ja,en", preferred);
        Assert.Equal(expectedLanguage, images[0].Language);
        Assert.Equal("ja", images[1].Language);
        Assert.Equal(ImageType.Backdrop, images[2].Type);
        Assert.EndsWith("/large.jpg", SimulateEmbyAutoPick(images, ImageType.Primary, preferred).Url);
    }

    [Fact]
    public void PromotesJapaneseAheadOfEnglishForAllSeriesAndSeasonImageTypes()
    {
        var data = JObject.Parse("""
            {
              posters: [
                {file_path:'/poster-en-rated.jpg',width:667,height:1000,iso_639_1:'en',vote_average:3.334},
                {file_path:'/poster-ja-large.jpg',width:2000,height:3000,iso_639_1:'ja',vote_average:1.75},
                {file_path:'/poster-ja-small.jpg',width:1405,height:2108,iso_639_1:'ja',vote_average:0},
                {file_path:'/poster-none.jpg',width:1920,height:2831,vote_average:3.334}
              ],
              backdrops: [
                {file_path:'/bg-en.jpg',width:2752,height:1548,iso_639_1:'en',vote_average:5},
                {file_path:'/bg-ja.jpg',width:1920,height:1080,iso_639_1:'ja',vote_average:0},
                {file_path:'/bg-none.jpg',width:3178,height:1788,vote_average:0}
              ],
              logos: [
                {file_path:'/logo-en.png',width:1833,height:442,iso_639_1:'en',vote_average:5},
                {file_path:'/logo-ja.png',width:1000,height:230,iso_639_1:'ja',vote_average:0}
              ]
            }
            """);
        var extra = new[]
        {
            new RemoteImageInfo { ProviderName = "EmbyBangumi", Type = ImageType.Banner, Language = "en", Url = "https://artworks.thetvdb.com/banner-en.jpg", Width = 758, Height = 140 },
            new RemoteImageInfo { ProviderName = "EmbyBangumi", Type = ImageType.Banner, Language = "jpn", Url = "https://artworks.thetvdb.com/banner-ja.jpg", Width = 758, Height = 140 }
        };

        var series = Images.TmdbImages(data, new Series(), "zh,ja,en", "zh-CN", extra);
        Assert.EndsWith("/poster-ja-large.jpg", SimulateEmbyAutoPick(series, ImageType.Primary, "zh-CN").Url);
        Assert.EndsWith("/logo-ja.png", SimulateEmbyAutoPick(series, ImageType.Logo, "zh-CN").Url);
        Assert.EndsWith("/bg-ja.jpg", SimulateEmbyAutoPick(series, ImageType.Thumb, "zh-CN").Url);
        Assert.EndsWith("/bg-ja.jpg", SimulateEmbyAutoPick(series, ImageType.Backdrop, "zh-CN").Url);
        Assert.EndsWith("/banner-ja.jpg", SimulateEmbyAutoPick(series, ImageType.Banner, "zh-CN").Url);
        Assert.Equal("ja", series.Single(x => x.Url.EndsWith("/poster-ja-small.jpg")).Language);

        var season = Images.TmdbImages(data, new Season(), "zh,ja,en", "zh-CN");
        Assert.EndsWith("/poster-ja-large.jpg", SimulateEmbyAutoPick(season, ImageType.Primary, "zh-CN").Url);
        Assert.Equal("ja", season.Single(x => x.Url.EndsWith("/poster-ja-small.jpg")).Language);
    }

    [Theory]
    [InlineData("zh,ja,en,none", "/zh.jpg", "zh")]
    [InlineData("ja,en,none", "/ja.jpg", "zh")]
    [InlineData("en,none", "/en.jpg", "en")]
    [InlineData("none", "/none.jpg", null)]
    public void FallsBackFromChineseToJapaneseToEnglishToUntagged(string available, string expectedPath, string expectedLanguage)
    {
        var posters = new JArray();
        foreach (var lang in available.Split(','))
        {
            posters.Add(new JObject
            {
                ["file_path"] = $"/{lang}.jpg",
                ["width"] = 1000,
                ["height"] = 1500,
                ["iso_639_1"] = lang == "none" ? null : lang,
                ["vote_average"] = lang == "en" ? 9 : 1
            });
        }
        var images = Images.TmdbImages(new JObject { ["posters"] = posters }, new Series(), "zh,ja,en", "zh-CN");
        var picked = SimulateEmbyAutoPick(images, ImageType.Primary, "zh-CN");
        Assert.EndsWith(expectedPath, picked.Url);
        Assert.Equal(expectedLanguage, picked.Language);
        if (available.Contains("zh") && available.Contains("ja"))
            Assert.Equal("ja", images.Single(x => x.Url.EndsWith("/ja.jpg")).Language);
    }

    [Fact]
    public void KeepsEpisodeStillsInTmdbOrderWithoutLanguagePreference()
    {
        var data = JObject.Parse("""
            {
              stills: [
                {file_path:'/still-default.jpg',width:1280,height:720,vote_average:5},
                {file_path:'/still-zh.jpg',width:1280,height:720,iso_639_1:'zh',vote_average:0},
                {file_path:'/still-ja.jpg',width:1280,height:720,iso_639_1:'ja',vote_average:0},
                {file_path:'/still-en.jpg',width:1280,height:720,iso_639_1:'en',vote_average:0}
              ]
            }
            """);
        var stills = Images.TmdbImages(data, new Episode(), "zh,ja,en", "zh-CN");
        Assert.Equal(
            new[] { "/still-default.jpg", "/still-zh.jpg", "/still-ja.jpg", "/still-en.jpg" },
            stills.Select(x => new Uri(x.Url).AbsolutePath.Replace("/t/p/original", "")));
        Assert.All(stills, x => Assert.Null(x.Language));
        Assert.EndsWith("/still-default.jpg", SimulateEmbyAutoPick(stills, ImageType.Primary, "zh-CN").Url);
    }

    [Fact]
    public void AdaptsExternalSeasonPostersForEmbyLanguageFiltering()
    {
        var posters = new[]
        {
            new RemoteImageInfo { ProviderName = "EmbyBangumi", Type = ImageType.Primary, Language = "en", Url = "https://artworks.thetvdb.com/en.jpg", Width = 680, Height = 1000 },
            new RemoteImageInfo { ProviderName = "EmbyBangumi", Type = ImageType.Primary, Language = "ja", Url = "https://artworks.thetvdb.com/ja.jpg", Width = 680, Height = 1000 }
        };
        var adapted = Images.OrderAndAdapt(posters, new Season(), "zh,ja,en", "zh-CN");
        var picked = SimulateEmbyAutoPick(adapted, ImageType.Primary, "zh-CN");
        Assert.EndsWith("/ja.jpg", picked.Url);
        Assert.Equal("zh", picked.Language);
    }

    sealed class ArtworkHandler : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            var json = req.RequestUri.AbsolutePath switch
            {
                "/3/tv/335790" => "{external_ids:{tvdb_id:474294}}",
                "/v4/login" => "{data:{token:'tok'}}",
                "/v4/series/474294/extended" => """
                    {
                      data: {
                        artworks: [
                          {type:1,language:'eng',width:758,height:140,score:10,image:'https://artworks.thetvdb.com/b-en.jpg'},
                          {type:1,language:'jpn',width:758,height:140,score:5,image:'https://artworks.thetvdb.com/b-ja.jpg'},
                          {type:2,language:'jpn',width:680,height:1000,score:10,image:'https://artworks.thetvdb.com/p-ja.jpg'},
                          {type:23,language:'jpn',width:800,height:310,score:10,image:'https://artworks.thetvdb.com/l-ja.png'}
                        ]
                      }
                    }
                    """,
                "/v3/tv/474294" => """
                    {
                      tvbanner: [{lang:'zh',likes:'1',url:'https://assets.fanart.tv/b-zh.jpg'}],
                      tvthumb: [{lang:'ja',likes:'2',url:'https://assets.fanart.tv/t-ja.jpg'},{lang:'en',likes:'5',url:'https://assets.fanart.tv/t-en.jpg'}],
                      hdtvlogo: [{lang:'zh',likes:'1',url:'https://assets.fanart.tv/l-zh.png'}]
                    }
                    """,
                _ => throw new InvalidOperationException(req.RequestUri.AbsoluteUri)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Fact]
    public async Task LoadsSeriesBannersThumbsAndLogosFromTvdbAndFanartAndCaches()
    {
        var handler = new ArtworkHandler();
        var cfg = new Settings { TMDB_API_KEY = "tm", TVDB_API_KEY = "tv", FANART_API_KEY = "fan" };
        var api = new Client(cfg, new Store(Path.GetTempFileName()), new HttpClient(handler));

        var extra = await api.SeriesArtwork("335790", default);
        var images = Images.TmdbImages(new JObject(), new Series(), "zh,ja,en", "zh-CN", extra);

        Assert.EndsWith("/b-zh.jpg", SimulateEmbyAutoPick(images, ImageType.Banner, "zh-CN").Url);
        Assert.EndsWith("/t-ja.jpg", SimulateEmbyAutoPick(images, ImageType.Thumb, "zh-CN").Url);
        Assert.EndsWith("/l-zh.png", SimulateEmbyAutoPick(images, ImageType.Logo, "zh-CN").Url);
        Assert.EndsWith("/p-ja.jpg", SimulateEmbyAutoPick(images, ImageType.Primary, "zh-CN").Url);

        int calls = handler.Calls;
        await api.SeriesArtwork("335790", default);
        Assert.Equal(calls, handler.Calls);
    }
}
