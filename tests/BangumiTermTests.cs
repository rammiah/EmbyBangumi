using System.Net;
using EmbyBangumi;
using Newtonsoft.Json.Linq;
using Xunit;

public class BangumiTermTests
{
    const string Id = "333622";
    const string Show = "貸した魔力は【リボ払い】で強制徴収";
    const string Summary = "魔藏库 [简介原文] 魔蔵庫";
    const string Text = "レントとエムピー";

    sealed class Handler(string scenario) : HttpMessageHandler
    {
        public int Searches, Details;
        public string Context;
        public JObject Options;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri;
            string json;
            if (uri.Host == "api.themoviedb.org")
            {
                json = uri.Query.Contains("ja-JP") ? "{overview:'" + Text + "'}" :
                    "{original_name:'" + Show + "',original_language:'ja',first_air_date:'2026-10-04',seasons:[],credits:{cast:[" +
                    "{original_name:'声優 甲',character:'Empee (voice)'},{original_name:'声優乙',character:'Lent (voice)'}," +
                    "{original_name:'声優丙',character:'Misa (voice)'}]}}";
            }
            else if (uri.Host == "api.bgm.tv" && uri.AbsolutePath == "/v0/search/subjects")
            {
                Searches++;
                var subject = JObject.FromObject(new { id = 606716, type = 2, platform = "TV", name = Show, date = "2026-10-03", summary = Summary });
                if (scenario == "missingDate") subject.Remove("date");
                if (scenario == "wrongDate") subject["date"] = "2026-10-02";
                if (scenario == "suffix") subject["name"] = Show + "第2期";
                var results = new JArray(subject);
                if (scenario == "ambiguous") results.Add(subject.DeepClone());
                json = new JObject { ["data"] = results }.ToString();
            }
            else if (uri.Host == "api.bgm.tv" && uri.PathAndQuery == "/subject/606716?responseGroup=large")
            {
                Details++;
                if (scenario == "offline") throw new HttpRequestException();
                json = """
                    {id:606716,crt:[{name:'レント',name_cn:'连特',actors:[{name:'声優乙'}]},
                        {name:'エムピー',name_cn:'艾姆菲',actors:[{name:'声優甲'}]},
                        {name:'ミサ',name_cn:'米莎',actors:[{name:'声優丙'}]},{name:'ミサ',name_cn:'米莎'},
                        {name:'ナミリア',name_cn:'',actors:[{name:'声優丙'}]},
                        {name:'ガイ',name_cn:'Guy'},{name:'ジン',name_cn:'仁'},{name:'ジン',name_cn:'金'}]}
                    """;
            }
            else
            {
                var body = JObject.Parse(await request.Content.ReadAsStringAsync(ct));
                string answer;
                if (body["translation_options"] is JObject options)
                {
                    Options = options;
                    answer = "译文";
                }
                else
                {
                    Context += (string)body["messages"].Last["content"];
                    answer = "{terms:[{language:'ja',source:'エムピー',target:'模型译名'},{language:'ja',source:'魔蔵庫',target:'魔藏库'}]}";
                }
                json = JObject.FromObject(new { choices = new[] { new { message = new { content = answer } } } }).ToString();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    static Client Create(Store db, Handler handler, bool auto = true) => new(new Settings
    {
        TMDB_API_KEY = "test",
        DASHSCOPE_BASE_URL = "https://example.org/v1",
        TRANSLATION_ENABLED = true,
        TERMINOLOGY_ENABLED = true,
        TERMINOLOGY_AUTO_APPLY = auto
    }, db, new HttpClient(handler));

    static async Task Localize(Client api)
    {
        var item = new JObject { ["name"] = "葛藤", ["overview"] = "" };
        await api.Localize(Id, item, new EpisodeRow { S = 1, E = 11 }, default);
        Assert.Equal("译文", (string)item["overview"]);
    }

    [Fact]
    public async Task CorrectsAutomaticNamesBeforeExtractionAndPreservesManualNames()
    {
        var db = new Store(Path.GetTempFileName());
        db.Put(Store.Terms, Id, """
            [{language:'ja',source:'エムピー',target:'Empee',manual:false},
             {language:'ja',source:'レント',target:'手工',manual:true},
             {language:'en',source:'Empee',target:'Empee',category:'角色',manual:false}]
            """);
        var handler = new Handler("ok");
        var api = Create(db, handler);
        await Task.WhenAll(Localize(api), Localize(api));
        Assert.Equal(1, handler.Searches);
        Assert.Equal(1, handler.Details);
        Assert.Contains(Summary, handler.Context);
        Assert.Contains("艾姆菲", handler.Context);
        Assert.Equal("Japanese", (string)handler.Options["source_lang"]);
        Assert.Equal(new[] { "艾姆菲", "手工" }, handler.Options["terms"].Select(t => (string)t["target"]));
        var known = db.List(Store.Terms, Id);
        var imported = known.Single(x => (string)x["source"] == "エムピー");
        Assert.False((bool)imported["manual"]);
        Assert.Equal("bangumi", (string)imported["origin"]);
        Assert.DoesNotContain("Empee (voice)", handler.Context);
        Assert.Equal("Empee", (string)imported["english"]);
        Assert.Equal(new[] { "艾姆菲", "手工", "米莎", "魔藏库" }, known.Select(t => (string)t["target"]));
        Assert.Equal(new[] { "连特", "模型译名" }, db.List(Store.Conflict, Id).Select(t => (string)t["target"]));
        await api.Translate(Id, "Lent", "en", default);
        Assert.Equal("手工", (string)Assert.Single(handler.Options["terms"])["target"]);
    }

    [Fact]
    public async Task UsesOneTranslationForBothNamesAndSkipsAmbiguousVoiceActors()
    {
        var db = new Store(Path.GetTempFileName());
        db.Put(Store.Conflict, Id, "[{language:'en',source:'Empee',target:'旧建议',manual:false}]");
        var handler = new Handler("ok");
        var api = Create(db, handler);
        await Localize(api);
        await api.Translate(Id, "Empee, Lent, Misa", "en", default);
        Assert.Equal("English", (string)handler.Options["source_lang"]);
        Assert.Equal(new[] { "Empee", "Lent" }, handler.Options["terms"].Select(t => (string)t["source"]));
        Assert.Equal(new[] { "艾姆菲", "连特" }, handler.Options["terms"].Select(t => (string)t["target"]));
        Assert.DoesNotContain(db.List(Store.Conflict, Id), t => (string)t["language"] == "en");

        var terms = db.List(Store.Terms, Id);
        terms.Single(t => (string)t["source"] == "エムピー")["target"] = "新译名";
        db.Put(Store.Terms, Id, terms.ToString());
        await api.Translate(Id, "Empee, Lent, Misa", "en", default);
        Assert.Equal("新译名", (string)handler.Options["terms"][0]["target"]);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RetainsManualEnglishTermsAndRespectsAutoApply(bool manual, bool auto)
    {
        var db = new Store(Path.GetTempFileName());
        db.Put(Store.Terms, Id, JArray.FromObject(new[] { new { language = "en", source = "Empee", target = "保留", manual } }).ToString());
        var handler = new Handler("ok");
        var api = Create(db, handler, auto);
        await Localize(api);
        await api.Translate(Id, "Empee", "en", default);
        Assert.Equal("保留", (string)Assert.Single(handler.Options["terms"])["target"]);
    }

    [Fact]
    public async Task QueuesBangumiSuggestionsWhenAutoApplyIsOff()
    {
        var db = new Store(Path.GetTempFileName());
        var api = Create(db, new Handler("ok"), false);
        await Localize(api);
        db.Clear(Store.Records);
        await Localize(api);
        Assert.Empty(db.List(Store.Terms, Id));
        Assert.Single(db.List(Store.Conflict, Id), t => (string)t["target"] == "艾姆菲");
    }

    [Theory]
    [InlineData("missingDate")]
    [InlineData("wrongDate")]
    [InlineData("suffix")]
    [InlineData("ambiguous")]
    [InlineData("offline")]
    public async Task StillExtractsWhenBangumiNamesAreUnavailable(string scenario)
    {
        var db = new Store(Path.GetTempFileName());
        var handler = new Handler(scenario);
        await Localize(Create(db, handler));
        Assert.Equal(scenario == "offline" ? 1 : 0, handler.Details);
        Assert.Equal("模型译名", (string)handler.Options["terms"][0]["target"]);
    }
}
