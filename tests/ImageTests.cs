using EmbyBangumi;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Newtonsoft.Json.Linq;
using Xunit;

public class ImageTests
{
    [Fact]
    public void PrefersLargePortraitPostersAndKeepsBackdropsSeparate()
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
        Assert.Equal(3, series.Count);
        Assert.Equal("https://image.tmdb.org/t/p/original/large.jpg", series[0].Url);
        Assert.Equal(ImageType.Primary, series[0].Type);
        Assert.Equal(ImageType.Backdrop, series[2].Type);
        var season = Images.TmdbImages(data, new Season(), "zh,ja,en");
        Assert.Equal(2, season.Count);
        Assert.All(season, image => Assert.True(image.Height > image.Width));
        var still = Assert.Single(Images.TmdbImages(data, new Episode(), "zh,ja,en"));
        Assert.EndsWith("/still.jpg", still.Url);
    }
    [Theory]
    [InlineData("zh-CN", null)]
    [InlineData("zh-CN,ja", "ja")]
    [InlineData("ja-JP", "ja")]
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
        var visible = images.Where(x => x.Type == ImageType.Primary &&
            (x.Language == null || x.Language == "en" || preferred.Contains(x.Language)));
        Assert.EndsWith("/large.jpg", visible.First().Url);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("zh")]
    [InlineData(null)]
    public void PreservesJapaneseLabelWhenAnotherPosterIsVisible(string language)
    {
        var data = JObject.Parse("{posters:[{file_path:'/ja.jpg',width:900,height:1350,iso_639_1:'ja'},{file_path:'/other.jpg',width:600,height:900}]}");
        data["posters"][1]["iso_639_1"] = language;
        var images = Images.TmdbImages(data, new Series(), "zh,ja,en", "zh-CN");
        Assert.Equal("ja", images.Single(x => x.Url.EndsWith("/ja.jpg")).Language);
    }
}
