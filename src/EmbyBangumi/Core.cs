global using Newtonsoft.Json.Linq;
global using Newtonsoft.Json;
global using System.Net.Http;
global using System.Text;
global using System.Collections.Concurrent;
global using MediaBrowser.Model.Plugins;
using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace EmbyBangumi;

public class Settings : BasePluginConfiguration
{
    public string HTTP_PROXY_URL { get; set; }
    public string TMDB_API_KEY { get; set; }
    public string TMDB_LANGUAGE { get; set; } = "zh-CN";
    public string TMDB_COUNTRIES { get; set; } = "JP,CN";
    public string TVDB_API_KEY { get; set; }
    public string TVDB_PIN { get; set; }
    public string FANART_API_KEY { get; set; }
    public string DASHSCOPE_API_KEY { get; set; }
    public string DASHSCOPE_BASE_URL { get; set; }
    public bool TRANSLATION_ENABLED { get; set; }
    public string TRANSLATION_PROVIDER { get; set; } = "qwen-mt";
    public string TRANSLATION_MODEL { get; set; } = "qwen-mt-flash";
    public int TRANSLATION_MAX_CONCURRENCY { get; set; } = 2;
    public bool TERMINOLOGY_ENABLED { get; set; }
    public string TERMINOLOGY_MODEL { get; set; } = "qwen-plus";
    public bool TERMINOLOGY_AUTO_APPLY { get; set; } = true;
    public int TERMINOLOGY_MAX_CONCURRENCY { get; set; } = 1;
    public string TERMINOLOGY_PROMPT { get; set; } = "提取角色、别名、地名、组织、技能、称号和物品，排除普通词语。优先沿用已有简中译名。";
    public string IMAGE_LANGUAGES { get; set; } = "zh,ja,en";
    public int CACHE_TTL_HOURS { get; set; } = 24;
    public static Settings Dev(string path)
    {
        var cfg = new Settings();
        var values = new Dictionary<string, string>();
        foreach (var line in File.ReadLines(path))
        {
            var p = line.Split(new[] { '=' }, 2);
            if (p.Length == 2 && !line.TrimStart().StartsWith("#")) values[p[0].Trim()] = p[1].Trim().Trim('"', '\'');
        }
        foreach (var prop in typeof(Settings).GetProperties())
        {
            values.TryGetValue(prop.Name, out var v);
            v = Environment.GetEnvironmentVariable(prop.Name) ?? v;
            if (!string.IsNullOrEmpty(v)) prop.SetValue(cfg, Convert.ChangeType(v, prop.PropertyType));
        }
        return cfg;
    }
}

public class Store
{
    public const string Meta = "metadata_cache", Map = "episode_mappings", Terms = "translation_terms", Conflict = "term_conflicts", Records = "extraction_records", Translations = "translation_cache";
    readonly string db;
    readonly object gate = new();
    public static string Hash(params object[] parts)
    {
        using var h = SHA256.Create();
        return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(parts))));
    }
    static Store() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
    public Store(string path)
    {
        db = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        foreach (var table in new[] { Meta, Map, Terms, Conflict, Records, Translations })
            Run(table, "CREATE TABLE IF NOT EXISTS @t (k TEXT PRIMARY KEY,v TEXT,stamp INTEGER)");
    }
    string Run(string table, string sql, string k = "", string v = "", long cutoff = 0)
    {
        lock (gate)
        {
            using var con = new SqliteConnection(db);
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = sql.Replace("@t", table);
            cmd.Parameters.AddWithValue("$k", k);
            cmd.Parameters.AddWithValue("$v", v);
            cmd.Parameters.AddWithValue("$time", cutoff);
            return cmd.ExecuteScalar() as string;
        }
    }
    public string Get(string table, string key, int hours = 0) => Run(table, "SELECT v FROM @t WHERE k=$k AND stamp >= $time", key, "", hours > 0 ? DateTime.UtcNow.AddHours(-hours).Ticks : 0);
    public void Put(string table, string key, string value) => Run(table, "INSERT OR REPLACE INTO @t VALUES($k,$v,$time)", key, value, DateTime.UtcNow.Ticks);
    public void Clear(string table) => Run(table, "DELETE FROM @t");
    public JArray TermShows()
    {
        using var con = new SqliteConnection(db);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = $"""
            SELECT ids.k, m.v, t.v, c.v
            FROM (SELECT k FROM {Terms} UNION SELECT k FROM {Conflict}) ids
            LEFT JOIN {Meta} m ON m.k = 'tv/' || ids.k || '?language=zh-CN&append_to_response=credits'
            LEFT JOIN {Terms} t ON t.k = ids.k
            LEFT JOIN {Conflict} c ON c.k = ids.k
            WHERE ids.k <> '0'
            ORDER BY t.stamp DESC
            """;
        using var reader = cmd.ExecuteReader();
        var shows = new JArray();
        while (reader.Read())
        {
            var count = reader.IsDBNull(2) ? 0 : JArray.Parse(reader.GetString(2)).Count;
            var pending = reader.IsDBNull(3) ? 0 : JArray.Parse(reader.GetString(3)).Count;
            if (count + pending == 0) continue;
            var show = reader.IsDBNull(1) ? null : JObject.Parse(reader.GetString(1));
            shows.Add(new JObject
            {
                ["id"] = reader.GetString(0),
                ["name"] = show?["name"],
                ["original"] = show?["original_name"],
                ["date"] = show?["first_air_date"],
                ["count"] = count,
                ["pending"] = pending
            });
        }
        return shows;
    }
    public JArray List(string table, string id) => JArray.Parse(Get(table, id) ?? "[]");
}

public class EpisodeRow
{
    public int? BeforeSeason, BeforeEpisode, AfterSeason, Runtime;
    public int S, E, Season, Number, Absolute;
    public bool StandaloneSpecial;
    public string Id, Date, Title, TvId, Type;
    public static EpisodeRow Read(JToken x, bool tv = false) => new()
    {
        BeforeSeason = (int?)x["airsBeforeSeason"],
        BeforeEpisode = (int?)x["airsBeforeEpisode"],
        AfterSeason = (int?)x["airsAfterSeason"],
        Runtime = (int?)x["runtime"],
        S = (int)x[tv ? "seasonNumber" : "season_number"],
        E = (int)x[tv ? "number" : "episode_number"],
        Id = (string)x["id"],
        Date = (string)x[tv ? "aired" : "air_date"],
        Title = (string)x["name"],
        Type = (string)x["episode_type"],
        TvId = (string)x["tvdb_id"]
    };
}
public static class Mapping
{
    public static (int? season, int? number) Placement(EpisodeRow row, List<EpisodeRow> rows)
    {
        if (row.Season != 0) return default;
        // Emby retains an existing displayseason when the new placement is null.
        if (row.StandaloneSpecial) return (0, row.Number);
        if (row.BeforeSeason > 0) return (row.BeforeSeason, row.BeforeEpisode > 0 ? row.BeforeEpisode : 1);
        if (row.AfterSeason > 0) return (row.AfterSeason, 10000 + row.Number);
        if (!DateTime.TryParse(row.Date, out var date)) return default;
        var regular = rows.Where(x => x.Season > 0 && DateTime.TryParse(x.Date, out _)).OrderBy(x => x.Date).ToList();
        if (regular.Any(x => DateTime.Parse(x.Date) == date)) return default;
        var next = regular.FirstOrDefault(x => DateTime.Parse(x.Date) > date);
        if (next != null) return (next.Season, next.Number);
        return regular.Count == 0 ? default : (regular.Last().Season, 10000 + row.Number);
    }
    public static List<EpisodeRow> Split(IEnumerable<EpisodeRow> source)
    {
        var result = new List<EpisodeRow>();
        int s = 0;
        foreach (var group in source.OrderBy(x => x.S).ThenBy(x => x.E).GroupBy(x => x.S))
        {
            int offset = 0;
            bool start = true;
            foreach (var row in group)
            {
                if (start && group.Key > 0) s++;
                row.Season = group.Key == 0 ? 0 : s;
                row.Number = row.E - offset;
                result.Add(row);
                start = row.Type == "finale" && group.Key > 0;
                if (start) offset = row.E;
            }
        }
        return result;
    }
    static string SpecialTitle(EpisodeRow row)
    {
        var title = Regex.Replace(row.Title ?? "", @"^\s*第\s*\d+\s*[話话集]", "");
        return Regex.Replace(title, @"[「」『』／/]", "").Trim();
    }

    public static List<EpisodeRow> Match(List<EpisodeRow> tm, List<EpisodeRow> tv)
    {
        var output = new List<EpisodeRow>();
        foreach (bool special in new[] { false, true })
        {
            EpisodeRow[] Order(List<EpisodeRow> rows) => rows.Where(x => (x.S == 0) == special && x.S >= 0 && x.E > 0).OrderBy(x => x.S).ThenBy(x => x.E).ToArray();
            var a = Order(tm); var b = Order(tv);
            var matches = new Dictionary<EpisodeRow, EpisodeRow>();
            bool Compatible(EpisodeRow x, EpisodeRow y) => string.IsNullOrEmpty(x.TvId) || x.TvId == y.Id;
            void Pair(Func<EpisodeRow, EpisodeRow, bool> check)
            {
                var left = a.Where(x => !matches.ContainsKey(x)).ToList();
                var right = b.Except(matches.Values).ToList();
                foreach (var x in left)
                {
                    var ys = right.Where(y => Compatible(x, y) && check(x, y)).ToList();
                    if (ys.Count == 1 && left.Count(z => Compatible(z, ys[0]) && check(z, ys[0])) == 1) matches[x] = ys[0];
                }
            }
            Pair((x, y) => x.TvId != null && x.TvId == y.Id);
            Pair((x, y) => !string.IsNullOrWhiteSpace(x.Title) && x.Title == y.Title && x.Date == y.Date);
            Pair((x, y) => !string.IsNullOrEmpty(x.Date) && x.Date == y.Date);
            Pair((x, y) => !string.IsNullOrWhiteSpace(x.Title) && x.Title == y.Title);
            if (special)
            {
                // Multi-part specials may use quoted segments instead of slash separators.
                var titles = a.Concat(b).Distinct().ToDictionary(x => x, SpecialTitle);
                Pair((x, y) => titles[x].Length > 0 && titles[x] == titles[y]);

                // If TMDB is a strict superset, use its whole S00 numbering. Mixing the
                // two orders could give a TVDB special the slot of a TMDB-only episode.
                if (a.Length > b.Length && matches.Count == b.Length &&
                    a.DistinctBy(x => x.E).Count() == a.Length && b.DistinctBy(x => x.E).Count() == b.Length &&
                    a.All(x => matches.ContainsKey(x) || string.IsNullOrEmpty(x.TvId)))
                {
                    foreach (var x in a)
                    {
                        if (matches.TryGetValue(x, out var y)) ApplyOfficial(x, y);
                        else x.StandaloneSpecial = true;
                        x.Season = 0;
                        x.Number = x.E;
                        output.Add(x);
                    }
                    continue;
                }
            }
            if (!special && a.Length == b.Length && matches.Count > 0 && matches.ContainsKey(a[0]) && matches.ContainsKey(a[a.Length - 1]) &&
                matches.All(p => Array.IndexOf(a, p.Key) == Array.IndexOf(b, p.Value)) &&
                Enumerable.Range(0, a.Length).All(i => Compatible(a[i], b[i]) && (a[i].Date == null || b[i].Date == null || a[i].Date == b[i].Date)))
                for (int i = 0; i < a.Length; i++) matches[a[i]] = b[i];
            foreach (var pair in matches)
            {
                var y = pair.Value;
                if (b.Count(z => z.S == y.S && z.E == y.E) != 1) continue;
                ApplyOfficial(pair.Key, y);
                output.Add(pair.Key);
            }
        }
        return output.OrderBy(x => x.Season).ThenBy(x => x.Number).ToList();
    }

    static void ApplyOfficial(EpisodeRow x, EpisodeRow y)
    {
        x.Season = y.S; x.Number = y.E; x.TvId = y.Id;
        x.BeforeSeason = y.BeforeSeason; x.BeforeEpisode = y.BeforeEpisode; x.AfterSeason = y.AfterSeason;
        x.Date = y.Date ?? x.Date;
    }

    public static List<(EpisodeRow source, EpisodeRow special)> SpecialCandidates(
        List<EpisodeRow> tm, List<EpisodeRow> tv, List<EpisodeRow> matched)
    {
        var candidates = new List<(EpisodeRow, EpisodeRow)>();
        if (matched.Count == tm.Count) return candidates;
        var used = matched.Select(x => x.TvId).ToHashSet();
        var byId = tv.ToLookup(y => y.Id);
        var byNumber = tv.Where(y => y.S == 0).ToLookup(y => y.E);
        var specials = tv.Where(y => y.S == 0 && y.E > 0 && !string.IsNullOrEmpty(y.Id) && !used.Contains(y.Id)
            && byNumber[y.E].Count() == 1 && byId[y.Id].Count() == 1).ToList();
        if (specials.Count == 0) return candidates;

        // A different release date must not move a special across an adjacent regular episode.
        static int? AirDay(EpisodeRow row) => DateOnly.TryParseExact(row.Date, "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? date.DayNumber : null;
        var regular = tm.Where(x => x.S > 0 && x.E > 0).Select(x => (row: x, day: AirDay(x)))
            .Where(x => x.day.HasValue).OrderBy(x => x.day).ToList();
        var resolved = matched.ToHashSet();
        for (int i = 0; i < regular.Count; i++)
        {
            var (x, day) = regular[i];
            if (x.Absolute <= 0 || resolved.Contains(x)) continue;
            foreach (var y in specials)
            {
                if (!string.IsNullOrEmpty(x.TvId) && x.TvId != y.Id) continue;
                if (AirDay(y) is not int aired || Math.Abs(day.Value - aired) > 3) continue;
                if (i > 0 && regular[i - 1].day >= aired) continue;
                if (i + 1 < regular.Count && regular[i + 1].day <= aired) continue;
                if (x.Runtime > 0 && y.Runtime > 0 && Math.Abs(x.Runtime.Value - y.Runtime.Value) > 5) continue;
                candidates.Add((x, y));
            }
        }
        return candidates;
    }

    public static void MatchAbsoluteSpecials(List<(EpisodeRow source, EpisodeRow special)> candidates,
        List<EpisodeRow> absolute, List<EpisodeRow> matched)
    {
        var byNumber = absolute.Where(x => x.S == 1).ToLookup(x => x.E);
        var byId = absolute.ToLookup(x => x.Id);
        foreach (var (source, special) in candidates)
        {
            var slot = byNumber[source.Absolute];
            if (slot.Count() != 1 || slot.First().Id != special.Id || byId[special.Id].Count() != 1) continue;
            ApplyOfficial(source, special);
            matched.Add(source);
        }
        matched.Sort((a, b) => (a.Season, a.Number).CompareTo((b.Season, b.Number)));
    }
}
