using System.Text;

namespace RssFeed.Tests;

public class FeedParserTests
{
    private static readonly Uri Site = new("https://site.test/feed");
    private static ParsedFeed Parse(string xml) => FeedParser.TryParse(Encoding.UTF8.GetBytes(xml), "utf-8", Site)!;

    [Fact]
    public void Reads_rss()
    {
        var feed = Parse("""
            <rss version="2.0" xmlns:media="http://search.yahoo.com/mrss/" xmlns:atom="http://www.w3.org/2005/Atom"><channel>
            <atom:link href="https://site.test/feed" rel="self"/><title>Site</title><link>https://site.test</link>
            <item><media:title>wrong</media:title><title>Tom &amp;amp; Jerry&amp;#8217;s game</title><link>/a</link><guid>1</guid>
            <description><![CDATA[<p>Hello <b>there</b></p><script>bad()</script>]]></description><category>PC</category>
            <media:thumbnail url="https://site.test/a.jpg"/><pubDate>Tue, 01 Dec 2026 10:00:00 EST</pubDate></item></channel></rss>
            """);
        var a = Assert.Single(feed.Articles);
        Assert.Equal(("Site", "https://site.test/"), (feed.Title, feed.SiteUrl));
        Assert.Equal(("Tom & Jerry’s game", "https://site.test/a", "Hello there"), (a.Title, a.Link, a.Summary));
        Assert.Equal("https://site.test/a.jpg", a.Image);
        Assert.Equal(["PC"], a.Tags);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero), a.Published);
    }

    [Fact]
    public void Reads_atom()
    {
        var a = Assert.Single(Parse("""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>Blog</title><link href="https://site.test/"/>
            <entry><id>x</id><title type="html">Hi</title><link rel="alternate" href="https://site.test/x"/>
            <category term="News"/><published>2026-12-01T10:00:00Z</published><content type="html">&lt;p&gt;Body&lt;/p&gt;</content></entry></feed>
            """).Articles);
        Assert.Equal(("Hi", "https://site.test/x", "Body"), (a.Title, a.Link, a.Summary));
        Assert.Equal(["News"], a.Tags);
    }

    [Fact]
    public void Survives_broken_xml_and_drops_script_links()
    {
        var a = Assert.Single(Parse("\n<?xml version=\"1.0\"?><rss><channel><title>S</title><item><title>Q&A&nbsp;time\u0008</title><link>javascript:alert(1)</link></item></channel></rss>").Articles);
        Assert.Equal("Q&A time", a.Title);
        Assert.Null(a.Link);
    }

    [Fact]
    public void Web_pages_are_not_feeds_but_can_point_to_one()
    {
        const string html = """
            <!doctype html><html><head><link rel="alternate" type="application/rss+xml" title="Comments" href="/comments/feed">
            <link rel=alternate type='application/rss+xml' href='/feed.xml'></head></html>
            """;
        Assert.Null(FeedParser.TryParse(Encoding.UTF8.GetBytes(html), "utf-8", Site));
        Assert.Equal("https://site.test/feed.xml", FeedParser.FindFeedLinks(html, Site)[0].AbsoluteUri);
    }

    [Fact]
    public void Opml_round_trips_folders()
    {
        Feed[] feeds = [new() { Url = "https://a.test/feed", Title = "A & B", Folder = "Gaming" }, new() { Url = "https://c.test/feed", Title = "C" }];
        var read = Opml.Read(Opml.Write(feeds));
        Assert.Equal([("https://a.test/feed", "A & B", "Gaming"), ("https://c.test/feed", "C", "")], read.Select(o => (o.Url, o.Title, o.Folder)));
    }
}
