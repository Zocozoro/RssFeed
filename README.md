# RSS reader with timed mutes

A feed reader that runs on your own PC. Mute a word for a day, a month or until a date you pick; articles
mentioning it disappear, then come back on their own when the mute ends.

## Run it

Double-click `Start RssFeed.cmd`, or open `RssFeed.slnx` in Visual Studio and press F5. It needs the .NET 10 SDK.
The app opens at http://localhost:5210. Feeds refresh every 15 minutes while it runs.

## How muting works

- Whole words, ignoring case and punctuation. "Rocky 4" also catches Rocky4, Rocky-4, Rocky IV and Rocky 4's.
- It does not know nicknames or synonyms: mute "World Cup, FIFA" to cover both.
- It checks the headline, the summary (first 400 characters), the site's tags and the link. The full article isn't checked.
- "Mark all read" skips muted articles, so they are still unread when they return.
- Articles older than 60 days are removed once their site drops them from its feed.

## Where things are

- `src/RssFeed`: the app. Matching rules are in `MuteMatcher.cs`; storage and filtering in `Store.cs`.
- `src/RssFeed/data`: your feeds, mutes and read state. Back this folder up; git ignores it.
- `tests/RssFeed.Tests`: run with `dotnet test`.
