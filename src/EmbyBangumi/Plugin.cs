using MediaBrowser.Common.Plugins;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Logging;
namespace EmbyBangumi;

public sealed class Plugin : BasePlugin<Settings>, IHasWebPages, IHasThumbImage
{
    public override string Name => "EmbyBangumi";
    public override Guid Id => new("f641aa10-433c-435d-bc86-211f80579602");
    public ImageFormat ThumbImageFormat => ImageFormat.Png;
    public Stream GetThumbImage() => typeof(Plugin).Assembly.GetManifestResourceStream("EmbyBangumi.Web.icon.png");
    public static Plugin Instance;
    public static Settings Config => Instance.Configuration;
    public static Store Db;
    public static Action<string> Log;
    static Client client;
    static readonly object Gate = new();
    public static Client Api { get { lock (Gate) return client ??= new Client(Config, Db, null, Log); } }
    public Plugin(IApplicationPaths paths, IXmlSerializer xml, ILogManager logs) : base(paths, xml)
    {
        Instance = this;
        Log = msg => logs.GetLogger(Name).Warn(msg);
        Directory.CreateDirectory(paths.DataPath);
        Db = new Store(Path.Combine(paths.DataPath, "EmbyBangumi.db"));
    }
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        lock (Gate)
        {
            base.UpdateConfiguration(configuration);
            client = null;
        }
    }
    public static string IdOf(IDictionary<string, string> ids) => ids != null && ids.TryGetValue("Tmdb", out var s) && int.TryParse(s, out _) ? s : null;
    public static string Picture(JToken p) => string.IsNullOrEmpty((string)p) ? null : "https://image.tmdb.org/t/p/original" + p;
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new()
        {
            Name = Name,
            DisplayName = Name,
            EmbeddedResourcePath = "EmbyBangumi.Web.config.html",
            EnableInMainMenu = true,
            MenuSection = "advanced",
            MenuIcon = "live_tv"
        };
        yield return new() { Name = "EmbyBangumi.js", IsMainConfigPage = false, EmbeddedResourcePath = "EmbyBangumi.Web.config.js" };
    }
}
