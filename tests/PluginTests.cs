using System.Runtime.CompilerServices;
using EmbyBangumi;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Drawing;
using Xunit;

public class PluginTests
{
    // Page and image metadata do not require a running Emby server or its database.
    readonly Plugin plugin = (Plugin)RuntimeHelpers.GetUninitializedObject(typeof(Plugin));

    [Fact]
    public void OpensMainConfigurationFromAdvancedMenu()
    {
        var pages = plugin.GetPages().ToArray();
        var entry = Assert.Single(pages, page => page.EnableInMainMenu);
        Assert.Same(Assert.Single(pages, page => page.IsMainConfigPage), entry);
        Assert.Equal("advanced", entry.MenuSection);
        Assert.Equal(plugin.Name, entry.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(entry.MenuIcon));
        Assert.Contains(entry.EmbeddedResourcePath, typeof(Plugin).Assembly.GetManifestResourceNames());
    }

    [Fact]
    public void ServesEmbeddedPngThumbnail()
    {
        IHasThumbImage thumbnail = plugin;
        Assert.Equal(ImageFormat.Png, thumbnail.ThumbImageFormat);
        using var stream = thumbnail.GetThumbImage();
        var signature = new byte[8];
        stream.ReadExactly(signature);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, signature);
    }
}
