using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using static EmbyBangumi.Plugin;
using static EmbyBangumi.Store;
namespace EmbyBangumi;

[Route("/EmbyBangumi/Admin", "POST")]
[Authenticated(Roles = "Admin")]
public class Command : IReturn<Reply>
{
    public string Action { get; set; }
    public string Text { get; set; }
    public string Series { get; set; }
    public string Language { get; set; }
}
public class Reply { public string Value { get; set; } }
public class AdminService : IService
{
    public async Task<object> Post(Command request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        var id = int.TryParse(request.Series, out var number) && number > 0 ? number.ToString() : "0";
        var reply = new Reply { Value = "成功" };
        try
        {
            if (request.Action is "list" or "save" && request.Series != id) throw new ArgumentException();
            switch (request.Action)
            {
                case "shows": reply.Value = Db.TermShows().ToString(); break;
                case "search":
                    var shows = await Api.SearchShows(request.Text, null, ct);
                    reply.Value = JArray.FromObject(shows.Select(x => new
                    {
                        id = (string)x["id"],
                        name = (string)x["name"],
                        original = (string)x["original_name"],
                        date = (string)x["first_air_date"]
                    })).ToString();
                    break;
                case "tmdb": await Api.Tmdb("configuration", ct, true); break;
                case "tvdb": await Api.Login(ct); break;
                case "translate": reply.Value = await Api.Translate(id, request.Text, request.Language, ct, true); break;
                case "extract": reply.Value = (await Api.Suggestions(request.Text, ct)).ToString(); break;
                case "preview":
                    if (id == "0") throw new ArgumentException();
                    var rows = await Api.Episodes(id, ct);
                    reply.Value = string.Join("\n", rows.Select(x => $"S{x.Season:00}E{x.Number:00} → TMDB S{x.S:00}E{x.E:00}  {x.Date} {x.Title}  {(x.Season == 0 ? Mapping.Placement(x, rows).ToString() : "")}")); break;
                case "list":
                case "save":
                    await Api.Locked("terms" + id, () =>
                    {
                        var old = Db.List(Terms, id);
                        var conflicts = Db.List(Conflict, id);
                        var revision = Hash(id, old, conflicts);
                        if (request.Action == "list")
                        {
                            reply.Value = new JObject { ["terms"] = old, ["pending"] = conflicts, ["revision"] = revision }.ToString();
                            return Task.FromResult(true);
                        }
                        var data = JObject.Parse(request.Text);
                        if ((string)data["revision"] != revision)
                        {
                            reply.Value = "失败 术语已更新，请重新读取后再保存";
                            return Task.FromResult(false);
                        }
                        var terms = (JArray)data["terms"];
                        var keys = new HashSet<(string, string)>();
                        foreach (JObject t in terms)
                        {
                            if (string.IsNullOrWhiteSpace((string)t["source"]) || string.IsNullOrWhiteSpace((string)t["target"]) || (string)t["language"] is not ("en" or "ja")) throw new ArgumentException();
                            if (!keys.Add(((string)t["language"], (string)t["source"]))) throw new ArgumentException();
                            if (!old.Any(x => JToken.DeepEquals(x, t))) t["manual"] = true;
                        }
                        var pending = (JArray)data["pending"];
                        if (pending == null) throw new ArgumentException();
                        Db.Put(Conflict, id, pending.ToString()); Db.Put(Terms, id, terms.ToString());
                        reply.Value = new JObject { ["terms"] = terms, ["pending"] = pending, ["revision"] = Hash(id, terms, pending) }.ToString();
                        return Task.FromResult(true);
                    }, ct); break;
                case "metadata": Db.Clear(Meta); Db.Clear(Map); break;
                case "translations": Db.Clear(Translations); break;
                case "reset": Db.Clear(Records); break;
                default: throw new ArgumentException();
            }
        }
        catch (Exception e) { reply.Value = "失败 " + e.GetType().Name; }
        return reply;
    }
}
