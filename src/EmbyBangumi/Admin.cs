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
            switch (request.Action)
            {
                case "tmdb": await Api.Tmdb("configuration", ct, true); break;
                case "tvdb": await Api.Login(ct); break;
                case "translate": reply.Value = await Api.Translate(id, request.Text, request.Language, ct, true); break;
                case "extract": reply.Value = (await Api.Suggestions(request.Text, ct)).ToString(); break;
                case "preview":
                    if (id == "0") throw new ArgumentException();
                    var rows = await Api.Episodes(id, ct);
                    reply.Value = string.Join("\n", rows.Select(x => $"S{x.Season:00}E{x.Number:00} → TMDB S{x.S:00}E{x.E:00}  {x.Date} {x.Title}  {(x.Season == 0 ? Mapping.Placement(x, rows).ToString() : "")}")); break;
                case "list": reply.Value = new JObject { { "terms", Db.List(Terms, id) }, { "pending", Db.List(Conflict, id) } }.ToString(); break;
                case "save":
                    await Api.Locked("terms" + id, () =>
                    {
                        var data = JObject.Parse(request.Text);
                        var terms = (JArray)data["terms"];
                        var old = Db.List(Terms, id);
                        foreach (JObject t in terms)
                        {
                            if (string.IsNullOrWhiteSpace((string)t["source"]) || string.IsNullOrWhiteSpace((string)t["target"]) || (string)t["language"] is not ("en" or "ja")) throw new ArgumentException();
                            if (!old.Any(x => JToken.DeepEquals(x, t))) t["manual"] = true;
                        }
                        var pending = (JArray)data["pending"];
                        Db.Put(Conflict, id, pending.ToString()); Db.Put(Terms, id, terms.ToString());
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
