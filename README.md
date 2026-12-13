![KwickWrapped](plugin/art/kwickwrapped.png)

# KwickWrapped

A year in review for the members of your Jellyfin server. **Add the plugin
and you are done:** it counts what members watch and works each member's
year out by itself. No other program, no outside service, no website.

Each member gets their own story: hours watched, top shows and movies, the
day they binged hardest, their longest streak, what time of day they watch,
which devices they use and how they rank on the server. They can save it as
a picture and share it.

![The recap video, made from the made-up sample data](docs/tv-slides.jpg)

## What you need

Jellyfin **12.4** or newer in the 12 line (the plugin is built for 12.4.0).
That is all.

## 1. Install the plugin

1. In Jellyfin's Dashboard open **Plugins**, then **Manage Repositories**,
   and add a repository with this address:

   ```
   https://raw.githubusercontent.com/Kwickflix/kwickwrapped/main/manifest.json
   ```

2. Open the catalogue, install **KwickWrapped**, and restart Jellyfin.
   The restart stops whatever members are watching, so pick a quiet time.

From that restart on, the plugin writes down every play as it happens.

## 2. Work the year out

1. In the Dashboard open **Plugins**, then **KwickWrapped**.
2. Press **Work It Out Now**. It takes a few seconds on a small server and
   up to a minute or two on a big one. The page then says how many accounts
   have a Wrapped.
3. Open `https://YOUR-JELLYFIN/KwickWrapped/Web/` while signed in and look at
   your own.
4. When it looks right, tick **Show The KwickWrapped Button On The Home
   Screen** and save.

That is the whole job. In December and January the plugin works the year out
again every night, so the cards keep up with what members watch. (During
January members are shown the year that just ended.)

### What the first year can show

The plugin can only count exactly from the day it was installed. For the part
of the year before that, it fills in once, from the best record your server
has:

- **The Playback Reporting plugin's record**, if you have had that plugin
  running. It holds every play with its length and the app it was on, so the
  part of the year it covers comes out close to exact. Out of the box that
  plugin keeps only **three months** ("Keep data for", on its own settings
  page), so its record usually starts part-way through the year.
- **Jellyfin's own memory**, for the months that record does not reach back
  to, or for the whole of that earlier part if you have no such record.
  Jellyfin remembers only the *last* time each member played each thing, and
  whether they finished it. So for those months: something watched three
  times counts once, a finished movie counts for its whole length, the
  "Where You Watch" card does not cover them, and something ticked "played"
  by hand counts as watched. (A whole season ticked off in one go counts as
  one episode, not the whole season.)

The plugin's page says which of the two it used, how far back the record
goes and how many plays came from each. Either way the cards are honest
about what the server knows, and next year is exact from the first of
January. **Look At The Past Again** on the plugin's page re-reads that
earlier part. Press it once if you are updating from 1.2.0.0, which used the
Playback Reporting record alone and left the months before it out, or if you
add Playback Reporting's record later.

Good to know:

- Plays shorter than two minutes are not counted ("started the wrong thing").
- Movies, episodes and music are counted. Live TV, trailers, books and
  photos are not.
- An account that watched under 5 hours or 10 plays in the year gets one
  short "quiet year" card instead of the full story. Both numbers, the time
  zone the year is counted in, and titles to leave out of everybody's year
  are settings on the plugin's page.
- The record is one small text file per month in Jellyfin's data folder
  (`data/kwickwrapped/plays/`): who, what, when, how long, which app. It
  never leaves your server. **Count What Members Watch** on the plugin's
  page switches it off.

### What members see, and what is private

- Members see a KwickWrapped button on Jellyfin's home screen in a web
  browser and the phone apps, and can come back to it any time. Pressing it
  opens their Wrapped on top of Jellyfin, with the home screen blurred
  behind it, so nobody leaves Jellyfin; closing it puts them back where they
  were. The page address above also works on its own, so you can post it.
- Each member only ever gets their own.
- The button is added by slipping one small script into Jellyfin's own web
  page as it is served. No Jellyfin file is changed, and unticking the
  setting takes it away.

**No member totals, on purpose.** Nothing a member can see (a card, the
saved picture, a video, the data their browser is sent) says how many
members the server has, how many watched a title, or any pair of numbers
that could be used to work it out. A member's rank is shown as a place (the
ten biggest watchers) or as a percentage (the rest of the top half), never
both, and the lower half are not ranked at all.

## When the year changes

Nothing is switched on or off by the calendar. The plugin goes on counting
every day of every year. What members are shown only changes when a year is
worked out (or a file is uploaded), and the home-screen button and the TV
library stay exactly as you ticked them.

| When | What the plugin does by itself | What is left to you |
|:--|:--|:--|
| December | Works the year out again every night (3:40 AM unless you move it in Scheduled Tasks), so the cards keep up. Until the numbers reach December 31 the cards say "Covers January 1 to" the last day counted. | Press **Work It Out Now** once and tick the home-screen button. |
| January | Still shows the year that just ended. From the night of January 1 the numbers hold the whole year. | Nothing. Leave the button on for as long as you want members to find it. |
| February to November | Counts the new year quietly and works nothing out. The cards a member would open are still last year's finished ones. | Untick the home-screen button (and **Show It On TVs**) when you want it put away. Nothing takes it away for you. |
| The next December | The first night works the new year out, and that takes the place of last year's. | Tick the button again if you had put it away. |

Worth knowing:

- **January belongs to the year that just ended; February starts the new
  one.** The nightly work and **Work It Out Now** both go by that. Pressed
  in January, the button works out the year that just ended. Pressed from
  February 1, it works out the new year so far, and **that takes the place
  of last year's cards**. With the home-screen button still on, members
  would then open a "year" a few weeks long. So between February and
  November, put the home-screen button away before pressing it, or leave it
  alone.
- **Only one year of cards is kept:** the last one worked out. To keep last
  year's, press **Download The Data File** before December. The record of
  plays itself is never thrown away (one small file a month).
- **The second year needs no filling in.** The first year is pieced together
  from before the plugin was installed (see above). After that the plugin
  was already counting on New Year's Day, so the whole year is its own.
- **What starts again with a new year's cards:** the home-screen button
  comes back at full size for members who had shrunk it. **Who Has Looked**
  starts from nothing (last year's counts stay in their own file on the
  server). The TV library goes away until that year's videos are ready (the
  server makes them by itself, see the TV recap below), and when they are,
  last year's videos are removed from the server. The one-time Android TV
  message goes out again.
- **If you upload a file instead** (the Tracearr way, below), the plugin
  never changes it and the nightly work stands aside. The file you uploaded
  stays until you upload another or press **Remove The Uploaded File**. So
  next December do one or the other, or members are still shown the old
  year. The plugin's page says which file is uploaded, and warns you when
  members are being shown an older year than the one being counted. The tool
  works on the current calendar year unless told otherwise:
  to make last year's finished file in January, name the year
  (`python pull.py 2026`, then `python compute.py 2026`).

## Sharing

The cards have **Save Picture** and **Share**. Share offers the phone's own
share sheet, Copy Picture, the usual networks, and an **Our Community**
row with your Discord, Telegram and forum if you set them on the plugin's
page. The name on the cards and the address printed on the saved picture
are set there too; left empty, the cards use your server's name.

A **share link** (a web address that shows one member's picture to whoever
opens it) needs a separate companion site that is not part of this project.
Without one, members share the picture itself. The **Stats Key** on the
plugin's page is only for such a site; ignore it otherwise.

## Who has looked

The plugin's page says how many members have opened their Wrapped, how many
reached the end, how many saved or shared the picture and how many watched
the video. It never records what anyone looked at inside their Wrapped, and
administrators are not counted.

---

Everything below is optional.

## The TV recap (optional)

The Jellyfin apps on TVs (Android TV, Fire TV, Roku, Apple TV and the rest)
cannot show the cards, but every one of them can play a video. So the plugin
makes each member a short full-HD video of their year, on the server, and
plays each member their own.

1. On the plugin's page tick **Show It On TVs** and save.

That is all. The server starts making the videos a few seconds later, with
the video tool Jellyfin already has (its own ffmpeg), one at a time and at a
low priority so members watching are not slowed down. The page shows how far
it has got, and you can leave the page: it carries on. As soon as the first
video is made, members find a library called **KwickWrapped** on their home
screen with one video in it, "Your KwickWrapped" and the year. Pressing play
shows each member their own. Unticking the setting takes the library away
again.

- **Who gets one.** Every account that is on your Jellyfin now and has
  numbers for the year. Accounts that were removed during the year get none,
  so the count on the page can be well under the number of accounts in the
  year's numbers. One more video, for "everyone", is shown to anybody
  without their own.
- **How long, how big.** About a minute and a half of video per member, 6 to
  9 MB each. On the test PC each took ten to fifteen seconds to make. One
  real Linux server went at about a minute a video, by the page's own
  estimate, so a few hundred members can take a few hours the first time,
  and a few gigabytes of room. It stops by itself, and says so, if the disk
  gets down to 700 MB free.
- **They keep themselves up to date.** When the year is worked out again (or
  another file is uploaded) only the members whose numbers changed get a new
  video. **Make The Videos Now** starts it straight away, **Stop Making
  Them** stops it (what is made is kept), and **Make Them All Again** is for
  when a video looks wrong. **Remove The Videos** deletes them; they are not
  made again until you press Make The Videos Now.
- **To have them ready before members see anything,** leave Show It On TVs
  unticked and press **Make The Videos Now**. Tick the box when they are
  done.
- **The last slide has a QR code** a member can point a phone at to see their
  cards and save their picture. It points at the cards page on your Jellyfin,
  at the address you open the plugin's page with. **Address Behind The QR
  Code** in the settings changes it (type `none` for no code). Set it if you
  reach Jellyfin by a different address than your members do.
- The slides carry your server's name (or **Name Shown On The Cards**), the posters
  from your own library, and music made by the plugin itself. Nothing is
  fetched from the internet.
- The video file names are a scramble of the account name, so the folder does
  not list who is who.
- Untick **Make The Videos On This Server** if you would rather make them on
  a computer and upload them (next).

### Making the videos on a computer instead

The same videos can be made by a small tool in this project (Python scripts,
run on your own computer) and uploaded. Worth it only if your server is too
weak to make them itself.

1. Get this project onto your computer: press the green **Code** button on
   GitHub and choose **Download ZIP**, then unzip it (or `git clone` it).
   You need a recent Python 3 (made and tested with 3.14),
   `pip install pillow numpy qrcode`, and [ffmpeg](https://ffmpeg.org/) so
   that typing `ffmpeg` in a terminal works.
2. On the plugin's page press **Download The Data File**. It holds every
   account's numbers, so keep it to yourself.
3. From the project's `tool` folder, name that file:

   ```
   python make_videos.py --data "C:\Users\you\Downloads\kwickwrapped-2026-jellyfin.json"
   ```

   It writes one video per account that still exists on your Jellyfin into
   `out/tv/YEAR/` (`--all` for every account in the file), plus
   `everyone.mp4` (the whole server's year, shown to anybody without a video
   of their own) and `poster.jpg`. About ten seconds and 5 to 8 MB per account. Add
   `--limit 3` to make just three so you can look first. A video is only
   made again when that account's numbers change.
4. On the plugin's page untick **Make The Videos On This Server**, then under
   **On TVs** open **Made the videos on a PC instead?**, press **Upload
   Videos**, select every file in `out/tv/YEAR/` and choose Open. Files
   already on the server are skipped, so it is safe to do again.
5. Tick **Show It On TVs** and save.

To put your own name on the slides and a QR code at the end, copy
`config.example.json` to `config.json` first and set `brand`, `timezone`
and `jellyfin_url` (the posters are read from there, and the QR code points
at the cards page on it; `share_page` sends people somewhere else). Without
it the slides use your server's name, letter tiles instead of posters and no
QR code. The Tracearr lines can stay as they are. Videos made this way are a
snapshot: make and upload them again when you want them to catch up with the
cards.

### Good to know, either way

- A member whose app cannot play the file as it is (Jellyfin has to convert
  it) is shown the shared "everyone" video, not their own.
- For the first few seconds after Jellyfin restarts, everybody gets the
  shared video.
- Once a member has watched it, Jellyfin drops it from their "Latest" row.
  It stays in the library.
- **Tell Members On Android TV** sends one on-screen message per member, the
  first time their Android TV app opens after the videos are ready. Other TV
  apps do not show such messages.

## Room on the server

The plugin's page has a **Room On The Server** section. It lists what
KwickWrapped keeps in Jellyfin's data folder, year by year, and how much room
each takes: the recap videos (by far the biggest part), the record of plays,
the counts of who looked, and the year's numbers.

- **Delete The (year) Videos** removes that year's recap videos and nothing
  else. For the year being shown, the TV library goes away with them and they
  are not made again until you press **Make The Videos Now**.
- **Delete Everything For (year)** removes the videos, the record of what
  members watched that year, the counts of who looked and the year's
  numbers. Members no longer have a Wrapped for that year.

Deleting cannot be undone. To keep a year's numbers first, press **Download
The Data File**.

## Using Tracearr's history instead (optional)

If you run [Tracearr](https://github.com/connorgallopo/Tracearr), it has
every play of the year already, so your first year can be exact even though
the plugin was only just installed. The tool reads the year out of Tracearr
and writes **one data file**, which you upload on the plugin's page. An
uploaded file is what members are shown from then on, in place of the
plugin's own count (**Where The Numbers Come From** on the plugin's page
changes that). The plugin never talks to Tracearr.

1. **Get the project and Python** as in step 1 of "Making the videos on a
   computer instead" above. The data file needs only Python itself: no
   ffmpeg and none of the `pip install` line (but see the time zone note
   under the settings table).

2. **Get an API key from Tracearr.** In Tracearr open **Settings** and
   generate an API key. The tool only ever reads history with it. (Your own
   Tracearr describes its API at `/api-docs`.)

3. **Tell the tool where Tracearr is.** Copy `config.example.json` to
   `config.json` and fill in the first two lines:

   ```json
   "tracearr_url": "https://tracearr.example.com",
   "tracearr_key": "the key you just made",
   ```

   Set `"timezone"` to yours (such as `America/New_York` or `Europe/London`)
   and `"brand"` to the name you want on the cards. Everything else can stay
   as it is for now. `config.json` holds your keys, so it is never committed.

4. **Copy the year's plays out of Tracearr.** In a terminal, from the `tool`
   folder:

   ```
   python pull.py
   ```

   The first run reads the whole year and can take a few minutes on a busy
   server. Later runs only read the current month again. Add a year
   (`python pull.py 2026`) to pull a different one.

5. **Build the data file.**

   ```
   python compute.py
   ```

   It writes `out/kwickwrapped-YEAR-jellyfin.json` and tells you how many
   accounts got a full Wrapped. If Tracearr watches more than one server it
   lists their names and asks you to pick one:
   `python compute.py 2026 --server "My Jellyfin"` (or set `tracearr_server`
   in `config.json`).

6. **Upload it.** On the plugin's page, under **Or Upload A File Instead**,
   choose the file and press **Upload File**.

Run steps 4 to 6 again whenever you like to bring the numbers up to date.
A new upload replaces the old one, and the year a member sees comes from the
file itself. With a file made this way, `python make_videos.py` needs no
`--data`: it finds the file in `out/`.

**Worth adding:** a Jellyfin API key in `config.json` too (Dashboard,
**API Keys**):

```json
"jellyfin_url": "https://jellyfin.example.com",
"jellyfin_key": "a Jellyfin API key",
```

With it, `compute.py` swaps the episode stills Tracearr knows for each
show's proper poster, and tags every account with its Jellyfin id so a
member who was renamed is still found. Without it accounts are matched by
username. It also lets `python send.py` upload the file for you instead of
step 6 (`python send.py --status` only asks what is loaded and changes
nothing; `python send.py --tv` uploads the videos).

Tracearr can also bring in history from other trackers, in its **Settings**
under **Import**
([Tracearr's import guide](https://docs.tracearr.com/getting-started/import)):
the Playback Reporting plugin and Jellystat. That guide lists no import from
Streamystats. KwickWrapped has only been tested with plays Tracearr recorded
itself, not with imported ones.

The data file holds, per account, only the finished numbers and titles: no
play-by-play list. It still says what each person watched most, so treat it
as private and only ever put it on your own Jellyfin. The two folders the
tool fills are private too and are never committed: `cache/` (the plays, as
copied from Tracearr) and `out/` (the data file and the videos).

### Settings in config.json

| Setting | What it does |
|:--|:--|
| `tracearr_url`, `tracearr_key` | Where your Tracearr is, and an API key for it |
| `tracearr_server` | The name Tracearr gives your Jellyfin server. Leave empty if it only watches one |
| `jellyfin_url`, `jellyfin_key` | Optional. Posters, matching accounts by id, and `send.py` |
| `timezone` | The time zone the year is counted in, such as `America/Chicago` |
| `brand`, `site` | The name on the cards and slides, and the address printed on the saved picture |
| `discord`, `telegram`, `forum` | Community links for the Share panel. A whole address or just the invite code |
| `share_page` | Where the TV video's QR code points. Empty means the cards page on your Jellyfin |
| `min_play_seconds` | Plays shorter than this are not counted (120) |
| `min_hours`, `min_plays` | Below either, a member gets the short "quiet year" card (5 and 10) |
| `top_shows`, `top_movies` | How many of each are listed (5) |
| `fan_minutes` | How much of a show somebody must have watched to count toward its fan ranking (30) |
| `exclude_titles` | Titles to leave out of everybody's Wrapped |
| `device_names` | Names for apps the tool does not know, such as your own: `{"myapp": "My App"}` matches any app Tracearr calls something with "myapp" in it |

If you only use the tool to make videos, the ones that matter are `brand`,
`timezone`, `jellyfin_url` and `share_page`. The rest are for making the
data file. What is typed on the plugin's page (name, address, community
links) wins over what an uploaded file carries.

Time zones outside the United States need Python's time zone data on
Windows: `pip install tzdata`.

## Try it before your own data

`sample/kwickwrapped-sample.json` is a whole data file of made-up accounts
watching made-up titles. To see the plugin working with it:

1. Make a Jellyfin user named `sample`.
2. Upload `sample/kwickwrapped-sample.json` on the plugin's page (**Or
   Upload A File Instead**).
3. Sign in as `sample` and open `/KwickWrapped/Web/`.

To look at the cards with no Jellyfin at all, serve this folder
(`python -m http.server 8000`) and open
`http://localhost:8000/web/preview.html`.

The sample is also the reference for the file's shape, if you want to make
one from some other record.

## What has been tested, and what has not

Tested, on Jellyfin 12.4:

- The plugin's own checks (`python tool/test_plugin.py --sample`, 221 of
  them when ffmpeg is on the computer, so that real videos are made).
- **The server making the videos itself** (1.3.0.0), on a Jellyfin 12.4 test
  server on Windows with made-up accounts: ticking Show It On TVs and
  nothing else, the videos were made with Jellyfin's own ffmpeg and its own
  drawing library, with real posters from the library and the QR code; the
  TV library appeared; each test account was played its own video and
  nobody in particular the shared one. Stop, Make Them All Again, deleting a
  year's videos and deleting everything for a year were pressed on the
  plugin's page, at phone width. The QR code was compared square for square
  with a well-known QR library, over nineteen addresses of every size it
  can hold.
- **The video maker starting on one real Linux server** (1.3.0.0): it found
  Jellyfin's own video tool and drawing library there, made the shared video
  and the first members' videos, and showed its progress on the plugin's
  page. The run had not finished when this was written.
- **The plugin's sums against the tool's.** The same plays were handed to
  both, and every account's year had to come out identical: on the made-up
  sample (about 10,000 plays) and on one real server's whole year of plays.
  They matched for every account.
- On a real Jellyfin 12.4 test server with made-up videos: the plugin writing
  plays down as a test member played things (through an app that reports in
  as it plays, and one that only says start and stop); a play still running
  when Jellyfin was shut down; Work It Out Now, the other buttons and the
  settings on the plugin's page, at desktop and phone width; the nightly
  task; filling in the past from Jellyfin's own memory, and from a Playback
  Reporting record; a member's cards and home-screen button from the
  plugin's own count; and the TV videos made from the downloaded data file.
- **A record written by the real Playback Reporting plugin** (version 19,
  installed on that test server from Jellyfin's own plugin list). Test
  accounts played an episode, a movie, a music track and a play paused for a
  minute, each as a different app. The catch-up read that plugin's record
  and got every one right: who, what, when, how long and which kind of
  device. A play both plugins saw was counted once, not twice. The paused
  minute was left out, by that plugin and by this one.
- **That record joined with Jellyfin's own memory** (1.2.1.0), on the same
  test server: things a test member had been marked as watching in earlier
  months came in from Jellyfin's memory, the record's own plays came in from
  the record, and the member's year added up to exactly what was worked out
  by hand. The plays the record opens with were not counted a second time
  from Jellyfin's memory. Tried both as an update from 1.2.0.0 (with Look At
  The Past Again) and as a brand-new install.
- A music play and a paused play counted by this plugin itself, on that
  running server.
- From earlier versions, also on a test server: installing from a repository
  address, both uploads, the TV library showing for an ordinary member, a
  member's own video playing in the web player, restarts, and the Android TV
  message (with a stand-in for the app, not a real television).
- The cards in desktop and phone browsers.

Not tested:

- **A real change of year.** "When the year changes" above is how the plugin
  is written, and the pieces are checked one at a time: which year a date
  belongs to, the nightly work, one file taking the place of another. Nobody
  has yet run a server through a New Year with it.
- A Playback Reporting record that is months or years old, one that plugin
  has trimmed, or one written by an older version of it. The real one tested
  was written the same day, by version 19, so "the months before the record
  starts" were months that plugin had never seen, not months it had deleted.
- **The plugin's own counting on a Linux or Docker Jellyfin, and the video
  maker in Docker.** The test server ran on Windows; on one real Linux
  server the video maker was seen starting and making videos (above), and
  nothing else was looked at there. The video maker uses only what Jellyfin
  itself carries on every system (its ffmpeg and its drawing library), and
  if either is missing the plugin's page says so in plain words and nothing
  else is affected.
- **A whole run of hundreds of videos, seen through to the end.** The test
  server had three to make. A long run was seen starting on a real server,
  not finishing.
- The home-screen button's pop-up in the phone apps (it was tried in a
  browser on the test server).
- How long the catch-up from Jellyfin's own memory takes on a big server
  with a large library. It ran in a blink on the small test one.
- The music card itself on a running server. It needs an hour of music
  before it shows, and the test played a few minutes.
- **Any real TV app.** The TV recap was built against how those apps ask
  Jellyfin for a video, and checked with the web player and with requests
  made the way a TV app makes them. Nobody has yet pressed play on a real
  Android TV, Fire TV, Roku or Apple TV.
- The phone apps one by one.
- History imported into Tracearr from another tracker.
- Any Jellyfin older or newer than 12.4.
- Python older than 3.14, and any computer other than Windows for the tool.

## Building it yourself

You only need this if you change the plugin's code or the cards.

- The cards are written once, in `web/`. `python tool/stage.py` copies them
  into the plugin.
- `python tool/build_plugin.py` builds the plugin with Microsoft's .NET 10
  SDK and writes the zip and `manifest.json` into `plugin/repo/`. Set
  `"plugin_repo_url"` (your own web address) or `"github_repo"`
  (`"you/your-fork"`) in `config.json` so the manifest points at where you
  will put the zip.
- The plugin draws the video slides with SkiaSharp, the drawing library
  Jellyfin already carries, so it is not packed into the zip. The build
  takes SkiaSharp 3.119.4 (the one Jellyfin 12.4 has) from NuGet, or uses
  your server's own copy if you put its `SkiaSharp.dll` (and, for the test
  bench, `libSkiaSharp`) in `plugin/lib/`. Only the second way has been
  tried here.
- `python tool/test_plugin.py --sample` runs the built plugin on the test
  bench. Part of it hands the same made-up plays to the tool and to the
  plugin and checks that both work out the same year for every account.
  With ffmpeg on the computer it also makes a few real videos.
- `python tool/make_sample.py` writes the made-up sample again.

Raise the version in the plugin's `.csproj` (both lines) for every change
you publish, or Jellyfin will not see it as an update.

## Licence

GPL-3.0. See [LICENSE](LICENSE).

The recap videos are set in the Roboto typeface, which the plugin carries
inside it. Roboto is under the Apache License 2.0; its licence is in
`plugin/Jellyfin.Plugin.KwickWrapped/Video/Fonts/LICENSE-Roboto.txt`.

KwickWrapped is not part of, or endorsed by, Jellyfin, Tracearr or the
Playback Reporting plugin.
