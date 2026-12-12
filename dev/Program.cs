using EmbyBangumi;
if (args.Length == 0)
{
    var test = new Tests();
    foreach (var dir in new[] { "S01/", "Season 01/", "" }) test.FileName("/动画/租借女友 (2020)/" + dir);
    test.AbsoluteNumbering(); test.ReZero(); test.Specials(); test.Dev();
    await test.SharedModels(); await test.TvdbOutage();
    await test.Fallback(); await test.PagedMapping();
    await test.PrefersSeriesTermsAndOnlyFlagsLocalConflicts(true);
    await test.PrefersSeriesTermsAndOnlyFlagsLocalConflicts(false);
    Console.WriteLine("Offline tests passed");
}
else if (int.TryParse(args[0], out var id))
{
    var api = new Client(Settings.Dev(".env"), new Store("dev/cache.db"), null, Console.Error.WriteLine);
    try
    {
        if (args.Length == 3 && args[1] == "--posters" && int.TryParse(args[2], out int season))
        {
            var images = await api.SeasonPosters(id.ToString(), season, default);
            Console.WriteLine($"外部季海报 {images.Count} 张");
            foreach (var image in images) Console.WriteLine($"{image.Language} {image.Url}");
            return;
        }
        var rows = await api.Episodes(id.ToString(), default);
        if (args.Length > 1)
        {
            var (s, e) = Naming.Parse(args[1]);
            var row = Naming.Find(rows, s, e) ?? throw new InvalidOperationException("没有匹配的剧集");
            var data = await api.EpisodeDetails(id.ToString(), row, default);
            await api.Localize(id.ToString(), data, row, default);
            Console.WriteLine($"S{s:00}E{e:00} -> S{row.S:00}E{row.E:00} {data["name"]} {data["air_date"]} {data["still_path"]}");
            return;
        }
        foreach (var row in rows)
            Console.WriteLine($"S{row.Season:00}E{row.Number:00} -> S{row.S:00}E{row.E:00} {row.Type} {row.Title}");
    }
    catch (Exception e) { Console.Error.WriteLine(e.GetType().Name); Environment.ExitCode = 1; }
}
