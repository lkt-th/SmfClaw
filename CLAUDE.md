# SmfClaw

.NET 10 console app that exports boards or single topics from an SMF 2.0 (Simple Machines Forum) site to static,
offline-browsable HTML. The user speaks Thai; reply in Thai.

## Commands

    dotnet build
    dotnet run                                         # interactive prompt: /login, /topic 123, /board 5, /check, /exit
    dotnet run -- login  <forum-url> --user <name>     # prompts for the password, saves the session
    dotnet run -- board  <forum-url> 5 7 --max-topics 3
    dotnet run -- topic  <forum-url> 123               # number or topic link; --refresh re-downloads
    dotnet run -- check  <forum-url> [123]             # new posts in saved topics? changes no pages
    dotnet run -- logout <forum-url>
    dotnet run --project ui                            # window (Windows only); `dotnet build ui` builds both
    # release: run for ui/SmfClaw.Ui.csproj, then SmfClaw.csproj; needs the .NET 10 Desktop Runtime to run
    dotnet publish <project> -c Release -r win-x64 -p:PublishSingleFile=true -p:DebugType=none -o dist
    # without needing .NET installed: add these and use -o dist/standalone (downloads runtime packs from NuGet)
    #   -p:SelfContained=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
    python tests/run_tests.py                          # simulated forum; standard-library Python only

## Layout

- `Program.cs`, `Options.cs`, `Commands.cs`: startup, argument parsing, running a command
- `ui/`: WinForms window in Thai, a separate project so the command line stays cross-platform. It builds the
  same arguments as the command line, calls `Commands`, and shows Console output as its log. `LoginForm` opens at
  startup when there is no session, and when a download exits with code 3 (session expired).
  It saves to `C:\SmfClaw` by default, not Documents, which OneDrive may upload
- `Shell.cs`: interactive prompt; forwards each line to the same code as one-off commands
- `Progress.cs`: status line with speed and time left, redrawn in place; off when output is redirected
  (`SMFCLAW_PROGRESS=1` forces it on for tests)
- `ForumClient.cs`: HTTP, throttling, retries, cookies, login form, text decoding
- `SessionStore.cs`: saved login cookie per forum, under %APPDATA%/SmfClaw, plus
  `last-forum.txt` (address and user name, never the password). `SMFCLAW_DATA` overrides the folder; tests use it
- `Database.cs`: minimal SQLite wrapper; calls the system's own library (`winsqlite3.dll` on Windows, `libsqlite3`
  elsewhere), so there is still no NuGet package
- `Library.cs`: lists the topics saved in an output folder and deletes them. `smfclaw.db` there holds the list, and
  `index.html` is written from it. Every read syncs both with the files: unlisted pages are added (title from the old
  `index.html`, else the page), rows without files go, a damaged database is rebuilt,
  and a folder that cannot be written to is only read. The window syncs in the background. `IndexItem` must keep reading
  the indexes older versions wrote. Search and paging are a script in `index.html` over a full list of
  links, because a page opened from disk cannot read the database. The index hides topics first downloaded with
  a board (table `origins`, written before the pages are) while a saved board page links to them, until a search finds them; the window's list has them all
  The window sends the files to the Recycle Bin, as posts gone from the forum cannot be downloaded again
- `Checker.cs`: `check`; compares the live page holding the newest saved post with `_cache`
- `CHANGELOG.md`: in Thai, for users; embedded in the window and shown on its "มีอะไรใหม่" tab. Add a line under
  "ยังไม่ออกรุ่น" with every new feature or visible fix; on release, rename that heading to the version and set the same number in
  `Directory.Build.props`, which puts it in both exe files
- `Html.cs`: small tag scanner
- `Exporter.cs`: `ForumPage` (reads SMF markup) and `Exporter` (crawl, assets, link rewriting)

## Decisions to keep

- No NuGet packages. This was because NuGet was unreachable where it was written; AngleSharp is a
  reasonable swap if custom themes break the tag scanner.
- Cookies go to the forum host only. Redirects are followed by hand for that reason.
- Up to `--parallel` (default 8) downloads run at once, but requests to the forum still start `--delay`
  (default 0.2 s) apart so as not to get the user blocked, and a 429/503 pauses all of them. Other
  hosts are not delayed. Pages are loaded ahead; the walk itself stays sequential.
- Building rewrites each page twice: the first pass only starts the asset downloads. An asset's name is
  final before its stylesheet content is processed, so stylesheets that import each other cannot deadlock.
- The password is posted once, never retried, and never to a host other than the one given.
- Forms, scripts and `action=` links are removed from output because they can hold session tokens.
- Thai forums often declare TIS-620 but contain Windows-874; decode as 874 and write UTF-8.
- Pagination follows the smallest offset greater than the current one, from navigation links only,
  because posts can contain links to other pages of the same topic.
- `_cache` holds raw pages so that a stopped run can resume. `_cache/forum.txt` stops two
  forums from sharing one output folder. `--refresh` (topic only) skips the cache; a failed page keeps its old copy.
- A refresh never loses posts edited or deleted on the forum: a page is copied to `_cache/old_topic_*` before being
  overwritten, and kept whole while it holds a post version found nowhere else. Posts link to their versions.
  Versions compare text, links and pictures, without quote headers (relative dates). Only the first element with a
  post's number counts: the real site inserts blocks after posts 10 and 20 that repeat it.
- Pictures in posts are downloaded only with `--include-images`; otherwise pages link to the originals, or to
  copies saved by an earlier run. Theme images from stylesheets are always downloaded: a saved stylesheet is
  not rewritten later, so skipping them would be permanent.
- `index.html` keeps the entries of earlier runs in the same folder.

## Status

- Tests pass on Windows with .NET 10. They passed on Linux before the prompt, `topic` and parallel downloads were added.
- `login` works against a real forum; a complete `topic` or `board` export there is not yet confirmed.
- Next thing to check on the real site: `topic ... <number>`, then `board ... --max-topics 3`. If it reports
  "no topics/posts found", compare the theme's markup with the selectors in `ForumPage`.

## Never commit or print

Passwords, cookies, `cookie.txt`, `_cache/`, `smfclaw.db`, or exported pages from members-only boards.
