using System.Net;
using EmbyBangumi;
using MediaBrowser.Model.Entities;
using Newtonsoft.Json.Linq;
using Xunit;

public class BangumiTests
{
    const string Cover = "https://lain.bgm.tv/pic/cover/l/f9/ae/616808_F80Sl.jpg";
    const string Title = "野生のラスボスが現れた！";

    sealed class Handler(string scenario) : HttpMessageHandler
    {
        public int Searches;
        public int Downloads;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri.AbsoluteUri == Cover)
            {
                Downloads++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("image", null, "image/jpeg") };
            }
            string json;
            if (req.RequestUri.Host == "api.bgm.tv")
            {
                Searches++;
                Assert.Equal(HttpMethod.Post, req.Method);
                Assert.Equal("/v0/search/subjects", req.RequestUri.AbsolutePath);
                Assert.Contains("EmbyBangumi", req.Headers.GetValues("User-Agent").Single());
                Assert.Null(req.Headers.Authorization);
                var body = JObject.Parse(await req.Content.ReadAsStringAsync(ct));
                Assert.Equal(Title, (string)body["keyword"]);
                Assert.Equal(2, (int)body["filter"]["type"].Single());
                if (scenario == "offline") throw new HttpRequestException();
                var subject = new JObject
                {
                    ["id"] = 616808,
                    ["type"] = 2,
                    ["platform"] = "TV",
                    ["name"] = scenario == "unrelated" ? "別作品" : Title + "第2期",
                    ["date"] = "2026-10-03",
                    ["images"] = new JObject { ["large"] = scenario == "badHost" ? "https://other.example/1.jpg" : Cover }
                };
                var first = subject.DeepClone();
                first["id"] = 509355;
                first["name"] = Title;
                first["date"] = "2025-10-04";
                first["images"]["large"] = "https://lain.bgm.tv/pic/cover/l/first.jpg";
                var results = new JArray(first, subject);
                if (scenario == "ambiguous") results.Add(subject.DeepClone());
                json = new JObject { ["data"] = results }.ToString();
            }
            else
            {
                json = req.RequestUri.AbsolutePath switch
                {
                    "/3/tv/280042" => "{original_name:'" + Title + "',genres:[{id:16}],seasons:[{season_number:1}]}",
                    "/3/tv/280042/season/1" => "{episodes:[{season_number:1,episode_number:1,air_date:'2025-10-04'},{season_number:1,episode_number:12,episode_type:'finale'},{season_number:1,episode_number:13,air_date:'2026-10-03'}]}",
                    _ => throw new InvalidOperationException()
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    static Client Create(Handler handler) => new(new Settings { TMDB_API_KEY = "test" },
        new Store(Path.GetTempFileName()), new HttpClient(handler));

    [Fact]
    public async Task FindsSplitSeasonCoverWithoutTvdbAndReusesSearch()
    {
        var handler = new Handler("ok");
        var api = Create(handler);
        var poster = Assert.Single(await api.SeasonPosters("280042", 2, default));
        Assert.Equal(Cover, poster.Url);
        Assert.Equal(ImageType.Primary, poster.Type);
        Assert.Null(poster.Language);
        using var response = await api.Image(poster.Url, default);
        Assert.Equal(1, handler.Downloads);
        Assert.EndsWith("/first.jpg", Assert.Single(await api.SeasonPosters("280042", 1, default)).Url);
        Assert.Empty(await api.SeasonPosters("280042", 0, default));
        Assert.Equal(1, handler.Searches);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("ambiguous")]
    [InlineData("unrelated")]
    [InlineData("badHost")]
    public async Task SkipsUnusableBangumiResults(string scenario)
    {
        var handler = new Handler(scenario);
        Assert.Empty(await Create(handler).SeasonPosters("280042", 2, default));
        Assert.Equal(1, handler.Searches);
    }
}
