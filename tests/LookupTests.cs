using System.Net;
using EmbyBangumi;
using Newtonsoft.Json.Linq;
using Xunit;

public class LookupTests
{
    sealed class Requests : HttpMessageHandler
    {
        public int Calls;
        public int Active;
        public int Peak;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri;
            var path = uri.AbsolutePath;
            string json;
            if (path.EndsWith("/login")) json = "{data:{token:'t'}}";
            else if (path.EndsWith("/official"))
                json = new JObject
                {
                    ["data"] = new JObject
                    {
                        ["episodes"] = JArray.FromObject(Enumerable.Range(0, 8).Select(i => new
                        {
                            id = 100 + i,
                            seasonNumber = i == 0 ? 1 : 0,
                            number = Math.Max(i, 1),
                            aired = i <= 1 ? "2024-01-01" : "2024-01-02"
                        }))
                    }
                }.ToString();
            else if (path == "/3/tv/5") json = "{seasons:[{season_number:0},{season_number:1}],external_ids:{tvdb_id:10}}";
            else if (path.EndsWith("/season/1")) json = "{episodes:[{id:10,episode_number:1,season_number:1,air_date:'2024-01-01'}]}";
            else if (path.EndsWith("/season/0"))
                json = new JObject
                {
                    ["episodes"] = JArray.FromObject(Enumerable.Range(1, 7).Select(i => new
                    {
                        id = i,
                        episode_number = i,
                        season_number = 0,
                        air_date = i == 1 ? "2024-01-01" : "2024-01-02"
                    }))
                }.ToString();
            else
            {
                Assert.StartsWith("/3/tv/5/season/0/episode/", path);
                Assert.Contains("append_to_response=external_ids", uri.Query);
                Assert.Contains("language=zh-CN", uri.Query);
                var number = int.Parse(uri.Segments.Last());
                Assert.InRange(number, 2, 7);
                Interlocked.Increment(ref Calls);
                var active = Interlocked.Increment(ref Active);
                lock (this) Peak = Math.Max(active, Peak);
                await Task.Delay(25, ct);
                Interlocked.Decrement(ref Active);
                json = JObject.FromObject(new { name = "中文标题", external_ids = new { tvdb_id = 100 + number } }).ToString();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsolatesSpecialsAndReusesDetails(bool previousCache)
    {
        var db = new Store(Path.GetTempFileName());
        if (previousCache) db.Put(Store.Meta, "tv/5/season/0/episode/7/external_ids", "{tvdb_id:107}");
        var requests = new Requests();
        var api = new Client(new Settings { TMDB_API_KEY = "test", TVDB_API_KEY = "test" }, db, new HttpClient(requests));
        var rows = await api.Episodes("5", default);
        Assert.Equal(8, rows.Count);
        Assert.Equal("100", Naming.Find(rows, 1, 1).TvId);
        Assert.Equal("101", Naming.Find(rows, 0, 1).TvId);
        Assert.Equal("107", Naming.Find(rows, 0, 7).TvId);
        var detail = await api.EpisodeDetails("5", Naming.Find(rows, 0, 2), default);
        Assert.Equal("中文标题", (string)detail["name"]);
        Assert.Equal(previousCache ? 5 : 6, requests.Calls);
        Assert.InRange(requests.Peak, 2, 4);
    }
}
