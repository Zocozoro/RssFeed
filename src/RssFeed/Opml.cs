using System.Xml;
using System.Xml.Linq;

namespace RssFeed;

/// <summary>OPML is the format feed readers, Feedly included, use to swap subscription lists.</summary>
public static class Opml
{
    public static List<(string Url, string Title, string? Site, string Folder)> Read(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF', ' ', '\r', '\n')),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return [.. XDocument.Load(reader).Descendants("outline")
            .Select(o => (Url: ((string?)o.Attribute("xmlUrl"))?.Trim(), Outline: o))
            .Where(x => Uri.TryCreate(x.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
            .Select(x => (x.Url!, Name(x.Outline) ?? new Uri(x.Url!).Host, (string?)x.Outline.Attribute("htmlUrl"),
                x.Outline.Parent is { } p && p.Name == "outline" ? Name(p) ?? "" : ""))];
    }

    public static string Write(IEnumerable<Feed> feeds)
    {
        static XElement Outline(Feed f) => new("outline", new XAttribute("type", "rss"), new XAttribute("text", f.Title),
            new XAttribute("title", f.Title), new XAttribute("xmlUrl", f.Url), f.SiteUrl is null ? null : new XAttribute("htmlUrl", f.SiteUrl));
        var body = new XElement("body", feeds.GroupBy(f => f.Folder).SelectMany<IGrouping<string, Feed>, XElement>(g => g.Key == ""
            ? g.Select(Outline) : [new XElement("outline", new XAttribute("text", g.Key), new XAttribute("title", g.Key), g.Select(Outline))]));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
               new XElement("opml", new XAttribute("version", "1.0"), new XElement("head", new XElement("title", "Subscriptions")), body);
    }

    private static string? Name(XElement o) =>
        new[] { (string?)o.Attribute("title"), (string?)o.Attribute("text") }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
}
