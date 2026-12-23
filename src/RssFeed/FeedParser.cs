using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RssFeed;

public record ParsedFeed(string Title, string? SiteUrl, List<Article> Articles);

/// <summary>Reads RSS 2.0, RSS 1.0 (RDF) and Atom.</summary>
public static partial class FeedParser
{
    private const int SummaryLength = 400;

    public static ParsedFeed? TryParse(byte[] body, string? charset, Uri source)
    {
        var root = Load(body, charset)?.Root;
        if (root is null) return null;

        var atom = root.Name.LocalName == "feed";
        XElement? channel = atom ? root : root.Elements().FirstOrDefault(e => e.Name.LocalName == "channel");
        if (channel is null) return null;

        var items = atom ? Children(root, "entry")
            : root.Name.LocalName == "RDF" ? root.Elements().Where(e => e.Name.LocalName == "item")
            : Children(channel, "item");

        var articles = items.Select(i => ReadItem(i, atom, source)).DistinctBy(a => a.Id).ToList();
        var title = ToText(Child(channel, "title")?.Value);
        return new ParsedFeed(title.Length > 0 ? title : source.Host, ReadLink(channel, atom, source), articles);
    }

    private static Article ReadItem(XElement item, bool atom, Uri source)
    {
        var link = ReadLink(item, atom, source);
        var html = (atom ? Child(item, "summary") : Child(item, "description"))?.Value;
        var content = atom ? Child(item, "content")?.Value : Named(item, "encoded")?.Value;
        if (string.IsNullOrWhiteSpace(html)) html = content;

        var title = ToText(Child(item, "title")?.Value);
        var summary = ToText(html);
        var published = ParseDate((atom ? Child(item, "published") ?? Child(item, "updated") : Child(item, "pubDate"))?.Value
                                  ?? Named(item, "date")?.Value);
        var key = Child(item, atom ? "id" : "guid")?.Value.Trim();
        if (string.IsNullOrEmpty(key)) key = link ?? title + published;

        return new Article
        {
            Id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24],
            Title = title.Length > 0 ? title : Shorten(summary, 100) is { Length: > 0 } s ? s : "(untitled)",
            Link = link,
            Summary = Shorten(summary, SummaryLength),
            Image = ReadImage(item, source) ?? FirstImage(html, source) ?? FirstImage(content, source),
            Tags = [.. item.Elements().Where(e => e.Name.LocalName is "category" or "subject" or "keywords")
                .Select(e => ToText(atom ? (string?)e.Attribute("label") ?? (string?)e.Attribute("term") : e.Value))
                .Where(t => t.Length > 0).Distinct().Take(40)],
            Published = published ?? default,
        };
    }

    private static string? ReadLink(XElement e, bool atom, Uri source)
    {
        if (!atom)
        {
            var guid = Child(e, "guid");
            return WebUrl(Child(e, "link")?.Value, source)
                   ?? ((string?)guid?.Attribute("isPermaLink") != "false" && guid?.Value.Trim().StartsWith("http") == true ? WebUrl(guid.Value, source) : null);
        }
        var links = Children(e, "link").ToList();
        var best = links.FirstOrDefault(l => (string?)l.Attribute("rel") is null or "alternate") ?? (e.Name.LocalName == "entry" ? links.FirstOrDefault() : null);
        return WebUrl((string?)best?.Attribute("href"), source);
    }

    private static string? ReadImage(XElement item, Uri source)
    {
        foreach (var e in item.Descendants())
        {
            var url = (string?)e.Attribute("url") ?? (string?)e.Attribute("href");
            var type = (string?)e.Attribute("type") ?? (string?)e.Attribute("medium") ?? "";
            var isImage = e.Name.LocalName switch
            {
                "thumbnail" => true,
                "enclosure" => type.StartsWith("image"),
                "link" => (string?)e.Attribute("rel") == "enclosure" && type.StartsWith("image"),
                "content" when e.Name.NamespaceName.Contains("mrss") => type.StartsWith("image") || (type == "" && ImageFile().IsMatch(url ?? "")),
                _ => false,
            };
            if (isImage && WebUrl(url, source) is { } found) return found;
        }
        return null;
    }

    private static string? FirstImage(string? html, Uri source) =>
        html is not null && ImgTag().Match(html) is { Success: true } m ? WebUrl(WebUtility.HtmlDecode(m.Groups[1].Value), source) : null;

    /// <summary>Only http(s) survives, so a feed can't slip a javascript: link onto the page.</summary>
    public static string? WebUrl(string? url, Uri source) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(source, url.Trim(), out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    /// <summary>Feeds advertised in a web page's head, most likely one first.</summary>
    public static List<Uri> FindFeedLinks(string html, Uri page)
    {
        var found = new List<(Uri Url, bool Comments)>();
        foreach (Match tag in LinkTag().Matches(html))
        {
            var attrs = Attribute().Matches(tag.Value)
                .GroupBy(m => m.Groups[1].Value.ToLowerInvariant())
                .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Value.Trim('"', '\'')));
            var type = attrs.GetValueOrDefault("type", "").ToLowerInvariant();
            if (type.Contains("rss") || type.Contains("atom"))
                if (WebUrl(attrs.GetValueOrDefault("href"), page) is { } url)
                    found.Add((new Uri(url), (attrs.GetValueOrDefault("title", "") + url).Contains("comment", StringComparison.OrdinalIgnoreCase)));
        }
        return [.. found.OrderBy(f => f.Comments).Select(f => f.Url).Distinct()];
    }

    public static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = Weekday().Replace(text.Trim(), "");
        text = ZoneName().Replace(text, m => m.Value.ToUpperInvariant() switch
        {
            "EST" or "CDT" => "-05:00", "EDT" => "-04:00", "CST" or "MDT" => "-06:00",
            "MST" or "PDT" => "-07:00", "PST" => "-08:00", "BST" or "CET" => "+01:00", "CEST" => "+02:00", _ => "+00:00",
        });
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.ToUniversalTime() : null;
    }

    public static string ToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var text = Tag().Replace(Invisible().Replace(html, " "), " ");
        return Whitespace().Replace(WebUtility.HtmlDecode(text), " ").Trim();
    }

    private static string Shorten(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text.LastIndexOf(' ', max);
        return text[..(cut > max / 2 ? cut : max)].TrimEnd() + "…";
    }

    private static XDocument? Load(byte[] body, string? charset)
    {
        try { return Read(XmlReader.Create(new MemoryStream(body), Settings())); }
        catch (Exception e) when (e is XmlException or ArgumentException) { }

        // Plenty of real feeds are slightly broken: stray control characters, HTML-only entities, leading blank lines.
        Encoding encoding;
        try { encoding = Encoding.GetEncoding(charset?.Trim('"') ?? "utf-8"); } catch (ArgumentException) { encoding = Encoding.UTF8; }
        var text = BadChars().Replace(encoding.GetString(body), "").TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        text = NamedEntity().Replace(text, m => m.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos" ? m.Value
            : WebUtility.HtmlDecode(m.Value) is var d && d != m.Value ? d : "&amp;" + m.Value[1..]);
        text = BareAmpersand().Replace(text, "&amp;");
        try { return Read(XmlReader.Create(new StringReader(text), Settings())); }
        catch (XmlException) { return null; }
    }

    private static XDocument Read(XmlReader reader) { using (reader) return XDocument.Load(reader); }

    private static XmlReaderSettings Settings() => new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };

    // Same-namespace lookup, so <title> isn't confused with <media:title> and <link> with <atom:link>.
    private static IEnumerable<XElement> Children(XElement e, string name) => e.Elements(e.Name.Namespace + name);
    private static XElement? Child(XElement e, string name) => Children(e, name).FirstOrDefault();
    private static XElement? Named(XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);

    [GeneratedRegex(@"</?[a-zA-Z][^>]*>|<!--.*?-->", RegexOptions.Singleline)] private static partial Regex Tag();
    [GeneratedRegex(@"<(script|style)\b.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex Invisible();
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex(@"<img\b[^>]*?\ssrc\s*=\s*[""']([^""']+)", RegexOptions.IgnoreCase)] private static partial Regex ImgTag();
    [GeneratedRegex(@"\.(jpe?g|png|webp|gif|avif)(\?|$)", RegexOptions.IgnoreCase)] private static partial Regex ImageFile();
    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex LinkTag();
    [GeneratedRegex(@"([\w-]+)\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)")] private static partial Regex Attribute();
    [GeneratedRegex(@"^[A-Za-z]{3,9},\s*")] private static partial Regex Weekday();
    [GeneratedRegex(@"\b(UTC|UT|GMT|EST|EDT|CST|CDT|MST|MDT|PST|PDT|BST|CET|CEST)$", RegexOptions.IgnoreCase)] private static partial Regex ZoneName();
    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F]")] private static partial Regex BadChars();
    [GeneratedRegex(@"&([a-zA-Z][a-zA-Z0-9]*);")] private static partial Regex NamedEntity();
    [GeneratedRegex(@"&(?![a-zA-Z][a-zA-Z0-9]*;|#\d+;|#x[0-9a-fA-F]+;)")] private static partial Regex BareAmpersand();
}
