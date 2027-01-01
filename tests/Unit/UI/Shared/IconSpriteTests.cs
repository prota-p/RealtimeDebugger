using Bunit;
using RealtimeDebugger.UI.Components.Shared;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>The mapping between the bundled icons (general icons and observation marks) and <see cref="IconName"/>. If only a name is added and its symbol is forgotten, a &lt;use&gt; without a target silently becomes empty.</summary>
public sealed class IconSpriteTests
{
    [Fact]
    public void EveryIconName_ShouldResolveToASymbolInTheSprite()
    {
        using var context = new BunitContext();
        var sprite = context.Render<IconSprite>();
        var symbolIds = sprite.FindAll("symbol").Select(symbol => symbol.GetAttribute("id")).ToHashSet();

        foreach (var name in Enum.GetValues<IconName>())
        {
            var icon = context.Render<Icon>(parameters => parameters.Add(p => p.Name, name));
            var href = icon.Find("use").GetAttribute("href")!;

            Assert.StartsWith("#", href);
            Assert.Contains(href[1..], symbolIds);
        }
    }

    /// <summary>Symbols are all on the same 16 × 16 grid, on the premise that they are drawn with fill.</summary>
    [Fact]
    public void EverySymbol_ShouldUseTheSameGrid()
    {
        using var context = new BunitContext();
        var sprite = context.Render<IconSprite>();

        Assert.All(sprite.FindAll("symbol"), symbol => Assert.Equal("0 0 16 16", symbol.GetAttribute("viewBox")));
        Assert.All(sprite.FindAll("symbol path"), path => Assert.NotNull(path.GetAttribute("d")));
    }

    /// <summary>Roles are separated by folder. The embedded SVGs correspond to the catalog with nothing missing or extra, and the symbol id tells the role (general icons = rtd-icon-, observation marks = rtd-mark-).</summary>
    [Fact]
    public void EveryEmbeddedSvg_ShouldBeInTheCatalog_UnderItsRole()
    {
        using var context = new BunitContext();
        var symbolIds = context.Render<IconSprite>().FindAll("symbol").Select(symbol => symbol.GetAttribute("id")!).Order().ToList();
        var resources = typeof(IconSprite).Assembly.GetManifestResourceNames().Where(name => name.StartsWith("icons/", StringComparison.Ordinal)).ToList();

        var expected = resources
            .Select(name => name.StartsWith("icons/marks/", StringComparison.Ordinal)
                ? "rtd-mark-" + Path.GetFileNameWithoutExtension(name["icons/marks/".Length..])
                : "rtd-icon-" + Path.GetFileNameWithoutExtension(name["icons/general/".Length..]))
            .Order()
            .ToList();

        Assert.Equal(expected, symbolIds);
        Assert.Equal(Enum.GetValues<IconName>().Length, symbolIds.Count);
        Assert.Equal(7, symbolIds.Count(id => id.StartsWith("rtd-mark-", StringComparison.Ordinal)));
    }

    /// <summary>Icons are drawn with fill only (drawn with strokes, the thickness would change with the size and the icons would not match each other).</summary>
    [Fact]
    public void NoSymbol_ShouldDrawWithStrokes()
    {
        using var context = new BunitContext();
        var sprite = context.Render<IconSprite>();

        Assert.All(sprite.FindAll("symbol *"), shape => Assert.Null(shape.GetAttribute("stroke")));
        Assert.All(sprite.FindAll("symbol *"), shape => Assert.Equal("path", shape.LocalName));
    }
}
