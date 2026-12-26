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

    sealed class PartHandler(string bangumiCast, string episodeText, Func<string, string> extractReply) : HttpMessageHandler
    {
        public readonly List<string> Contexts = [];
        public JObject Options;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri;
            string json;
            if (uri.Host == "api.themoviedb.org")
            {
                if (uri.AbsolutePath.Contains("/season/1/episode/"))
                    json = JObject.FromObject(new { overview = episodeText }).ToString();
                else if (uri.AbsolutePath.EndsWith("/season/1"))
                    json = JObject.FromObject(new { overview = "", episodes = new[] { new { name = "第12話", overview = episodeText } } }).ToString();
                else
                    json = JObject.FromObject(new
                    {
                        name = "乱世千金倪亚·利斯顿",
                        original_name = "凶乱令嬢ニア・リストン",
                        original_language = "ja",
                        first_air_date = "2026-10-06",
                        overview = "",
                        seasons = new[] { new { season_number = 1 } },
                        credits = new { cast = Array.Empty<object>() }
                    }).ToString();
            }
            else if (uri.Host == "api.bgm.tv" && uri.AbsolutePath == "/v0/search/subjects")
            {
                json = JObject.FromObject(new
                {
                    data = new[]
                    {
                        new { id = 624085, type = 2, platform = "TV", name = "凶乱令嬢ニア・リストン", date = "2026-10-06", summary = "" }
                    }
                }).ToString();
            }
            else if (uri.Host == "api.bgm.tv" && uri.PathAndQuery == "/subject/624085?responseGroup=large")
            {
                json = bangumiCast;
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
                    var context = (string)body["messages"].Last["content"];
                    Contexts.Add(context);
                    answer = extractReply(context);
                }
                json = JObject.FromObject(new { choices = new[] { new { message = new { content = answer } } } }).ToString();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    static Client CreateCustom(Store db, HttpMessageHandler handler, bool auto = true) => new(new Settings
    {
        TMDB_API_KEY = "test",
        DASHSCOPE_BASE_URL = "https://example.org/v1",
        TRANSLATION_ENABLED = true,
        TERMINOLOGY_ENABLED = true,
        TERMINOLOGY_AUTO_APPLY = auto
    }, db, new HttpClient(handler));

    [Fact]
    public async Task DerivesBangumiNamePartsNormalizesDotsAndCorrectsStaleAliases()
    {
        var db = new Store(Path.GetTempFileName());
        const string seriesId = "312850";
        db.Put(Store.Terms, seriesId, """
            [{language:'ja',source:'リノキス・ファンク',target:'莉诺琪丝·法库',category:'角色',origin:'bangumi',manual:false},
             {language:'ja',source:'シャロ ・ホワイト',target:'夏珞·怀特',category:'角色',origin:'bangumi',manual:false},
             {language:'ja',source:'リノキス',target:'里诺基斯',category:'角色',manual:false},
             {language:'ja',source:'リーノ',target:'里诺',category:'角色',manual:false},
             {language:'ja',source:'ニア',target:'手工倪亚',category:'角色',manual:true}]
            """);

        var bgmCast = """
            {id:624085,crt:[
                {name:'ニア・リストン',name_cn:'倪亚·利斯顿'},
                {name:'リノキス・ファンク',name_cn:'莉诺琪丝·法库',info:{alias:[
                    {key:'zh',value:'黎诺'},{key:'en',value:'Rinokis Funk'},{key:'jp',value:'リーノ'}]}},
                {name:'シャロ ・ホワイト',name_cn:'夏珞·怀特'},
                {name:'レリアレッド・シルヴァー',name_cn:'蕾莉亚萝德·席尔瓦'},
                {name:'エスエラ・ブランケット',name_cn:'艾思艾菈·布拉凯特'}
            ]}
            """;
        var episodeText = "リノキスは新人女優シャロのメイクで冒険家「リーノ」に変身し、ファンクラブを避けてニアと合流する。";
        var handler = new PartHandler(bgmCast, episodeText, _ =>
            "{terms:[{language:'ja',source:'リノキス',target:'里诺基斯',category:'角色'},{language:'ja',source:'リーノ',target:'黎诺',category:'角色'}]}");
        var api = CreateCustom(db, handler);

        var item = new JObject { ["name"] = "第12集", ["overview"] = "" };
        await api.Localize(seriesId, item, new EpisodeRow { S = 1, E = 12 }, default);

        var known = db.List(Store.Terms, seriesId).ToDictionary(t => (string)t["source"], t => (string)t["target"]);
        Assert.Equal("莉诺琪丝·法库", known["リノキス・ファンク"]);
        Assert.Equal("莉诺琪丝", known["リノキス"]);
        Assert.Equal("黎诺", known["リーノ"]);
        Assert.Equal("夏珞·怀特", known["シャロ・ホワイト"]);
        Assert.Equal("夏珞", known["シャロ"]);
        Assert.Equal("手工倪亚", known["ニア"]);
        Assert.DoesNotContain("シャロ ・ホワイト", known.Keys);
        Assert.DoesNotContain("ファンク", known.Keys);
        Assert.DoesNotContain("ホワイト", known.Keys);
        Assert.DoesNotContain("エスエラ", known.Keys);
        Assert.DoesNotContain("ブランケット", known.Keys);

        var conflicts = db.List(Store.Conflict, seriesId);
        Assert.Empty(conflicts);

        var context = string.Join("\n", handler.Contexts);
        Assert.Contains("莉诺琪丝·法库", context);
        Assert.Contains("黎诺", context);
        Assert.Contains("蕾莉亚萝德·席尔瓦", context);
        Assert.DoesNotContain("里诺", context);

        // Katakana word boundaries prevent partial matches inside unrelated loanwords.
        await api.Translate(seriesId, "シニアとファンクラブ", "ja", default);
        Assert.Null(handler.Options["terms"]);

        await api.Translate(seriesId, "リノキスとリーノ", "ja", default);
        Assert.Equal(new[] { "莉诺琪丝", "黎诺" }, handler.Options["terms"].Select(t => (string)t["target"]));

        // Once extracted under the current Bangumi signature, later batches flag conflicts instead of overwriting.
        var nextHandler = new PartHandler(bgmCast, "リーノが再び登場する。", _ =>
            "{terms:[{language:'ja',source:'リーノ',target:'利诺',category:'角色'}]}");
        var nextApi = CreateCustom(db, nextHandler);
        await nextApi.Extract(seriesId, ["リーノが再び登場する。"], default);
        Assert.Equal("黎诺", (string)db.List(Store.Terms, seriesId).Single(t => (string)t["source"] == "リーノ")["target"]);
        Assert.Contains(db.List(Store.Conflict, seriesId), t => (string)t["source"] == "リーノ" && (string)t["target"] == "利诺");
    }

    [Fact]
    public async Task FiltersNoisyBangumiAliasesAndAmbiguousOrParticleParts()
    {
        var db = new Store(Path.GetTempFileName());
        const string seriesId = "312851";
        var bgmCast = """
            {id:624085,crt:[
                {name:'シュタルク',name_cn:'修塔尔克',info:{alias:['Stark',{key:'zh',value:'休塔尔克'}]}},
                {name:'水原千鶴',name_cn:'水原千鹤',info:{alias:[{key:'jp',value:'みずはらちづる'}]}},
                {name:'井ノ上たきな',name_cn:'井之上泷奈',info:{alias:[{key:'jp',value:'井ノ上 たきな'},{key:'zh',value:'井上泷奈'}]}},
                {name:'後藤ひとり',name_cn:'后藤一里',info:{alias:[{key:'nick',value:'ぼっち、波奇'}]}},
                {name:'アリス・ブラウン',name_cn:'爱丽丝·布朗'},
                {name:'ボブ・ブラウン',name_cn:'鲍勃·布劳恩'},
                {name:'ヴィクトル・フォン・ドゥーム',name_cn:'维克多·冯·杜姆'}
            ]}
            """;
        var episodeText = "アリスとブラウンとフォンとヴィクトルとぼっちが戦う。";
        var handler = new PartHandler(bgmCast, episodeText, _ => "{terms:[]}");
        var api = CreateCustom(db, handler);

        var item = new JObject { ["name"] = "第1集", ["overview"] = "" };
        await api.Localize(seriesId, item, new EpisodeRow { S = 1, E = 1 }, default);

        var known = db.List(Store.Terms, seriesId);
        Assert.Null(known.Single(t => (string)t["source"] == "シュタルク")["aliases"]);
        Assert.Null(known.Single(t => (string)t["source"] == "水原千鶴")["aliases"]);
        Assert.Null(known.Single(t => (string)t["source"] == "井ノ上たきな")["aliases"]);
        Assert.NotNull(known.Single(t => (string)t["source"] == "後藤ひとり")["aliases"]);

        var map = known.ToDictionary(t => (string)t["source"], t => (string)t["target"]);
        Assert.Equal("爱丽丝", map["アリス"]);
        Assert.Equal("维克多", map["ヴィクトル"]);
        Assert.DoesNotContain("ブラウン", map.Keys);
        Assert.DoesNotContain("フォン", map.Keys);

        var context = string.Join("\n", handler.Contexts);
        Assert.DoesNotContain("休塔尔克", context);
        Assert.DoesNotContain("井上泷奈", context);
        Assert.Contains("波奇", context);
    }

    [Fact]
    public async Task QueuesDerivedNamePartsWhenAutoApplyIsOff()
    {
        var db = new Store(Path.GetTempFileName());
        const string seriesId = "312852";
        var bgmCast = "{id:624085,crt:[{name:'リノキス・ファンク',name_cn:'莉诺琪丝·法库'}]}";
        var handler = new PartHandler(bgmCast, "リノキスが戦う。", _ => "{terms:[]}");
        var api = CreateCustom(db, handler, auto: false);

        var item = new JObject { ["name"] = "第1集", ["overview"] = "" };
        await api.Localize(seriesId, item, new EpisodeRow { S = 1, E = 1 }, default);

        Assert.Empty(db.List(Store.Terms, seriesId));
        var pending = db.List(Store.Conflict, seriesId);
        Assert.Contains(pending, t => (string)t["source"] == "リノキス・ファンク" && (string)t["target"] == "莉诺琪丝·法库");
        Assert.Contains(pending, t => (string)t["source"] == "リノキス" && (string)t["target"] == "莉诺琪丝");
    }
}
