# KwickWrapped

A year in review for the members of your Jellyfin server, made from your
[Tracearr](https://github.com/connorgallopo/Tracearr) history.

Each member gets their own story: hours watched, top shows and movies, the
day they binged hardest, their longest streak, what time of day they watch,
which devices they use and how they rank on the server. They can save it as
a picture and share it.

![The recap video, made from the made-up sample data](docs/tv-slides.jpg)

It has two parts:

- **A Jellyfin plugin.** It shows each signed-in member their own cards on a
  page inside Jellyfin, puts a button for it on the home screen, and can play
  each member a recap video on TVs.
- **A small tool** (Python scripts, run on your own computer). It reads the
  year's plays out of Tracearr and writes **one data file**. You upload that
  file on the plugin's page. Jellyfin itself is never asked what anybody
  watched, and the plugin never talks to Tracearr.

Nothing leaves your own machines. There is no outside service.

## What you need

- Jellyfin **12.4** or newer in the 12 line (the plugin is built for 12.4.0).
- Tracearr watching that server, for as much of the year as you want counted.
  KwickWrapped can only count what Tracearr holds. If your history is in
  Jellystat or the Playback Reporting plugin instead, see
  [Not using Tracearr?](#not-using-tracearr) below.
- A computer with a recent Python 3 (made and tested with 3.14). The data
  file needs nothing else installed. The TV videos also need
  `pip install pillow numpy qrcode` and [ffmpeg](https://ffmpeg.org/).

## 1. Install the plugin

1. In Jellyfin's Dashboard open **Plugins**, then **Manage Repositories**,
   and add a repository with this address:

   ```
   https://raw.githubusercontent.com/Kwickflix/kwickwrapped/main/manifest.json
   ```

2. Open the catalogue, install **KwickWrapped**, and restart Jellyfin.
   The restart stops whatever members are watching, so pick a quiet time.
3. The plugin's page is now in the Dashboard under Plugins. It says
   "Nothing is loaded yet" until you upload a data file.

## 2. Make the data file from Tracearr

This is the file the plugin needs: `kwickwrapped-YEAR-jellyfin.json`.

1. **Get this project onto your computer.** Press the green **Code** button
   on GitHub and choose **Download ZIP**, then unzip it (or `git clone` it).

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

6. **Upload it.** On the plugin's page in the Jellyfin Dashboard, under
   **Upload This Year's File**, choose the file and press **Upload File**.
   The page then says how many accounts are loaded.

Run steps 4 to 6 again whenever you like to bring the numbers up to date.
A new upload replaces the old one. The year a member sees comes from the
file itself, so next year's file is what moves everybody on.

**Optional but worth it:** put a Jellyfin API key in `config.json` too
(Dashboard, **API Keys**):

```json
"jellyfin_url": "https://jellyfin.example.com",
"jellyfin_key": "a Jellyfin API key",
```

With it, `compute.py` swaps the episode stills Tracearr knows for each
show's proper poster, and tags every account with its Jellyfin id so a
member who was renamed is still found. Without it accounts are matched by
username. It also lets `python send.py` upload the file for you instead of
step 6 (`python send.py --status` only asks what is loaded and changes
nothing).

### Not using Tracearr?

Jellyfin on its own does not keep a play-by-play history, so KwickWrapped
needs a tracker, and **Tracearr is the only one the tool reads today.** If
your year is in a different one, Tracearr can bring that history in. In
Tracearr open **Settings**, then **Import**
([Tracearr's import guide](https://docs.tracearr.com/getting-started/import)):

- **Jellyfin's Playback Reporting plugin:** Tracearr reads it straight from
  your server (the Jellyfin/Emby tab, **Check Plugin**).
- **Jellystat:** from a backup file you export in Jellystat (its Settings,
  Backup).

Then carry on from step 2 above. Two honest notes: KwickWrapped has only
been tested with plays Tracearr recorded itself, not with imported ones, and
Tracearr's guide lists no import from Streamystats.

### What is in the file, and what is private

The data file holds, per account, only the finished numbers and titles: no
play-by-play list. It still says what each person watched most, so treat it
as private and only ever put it on your own Jellyfin.

The two folders the tool fills are private too and are never committed:
`cache/` (the plays, as copied from Tracearr) and `out/` (the data file and
the videos).

**No member totals, on purpose.** Nothing a member can see (a card, the
saved picture, a video, the data their browser is sent) says how many
members the server has, how many watched a title, or any pair of numbers
that could be used to work it out. A member's rank is shown as a place (the
ten biggest watchers) or as a percentage (the rest of the top half), never
both, and the lower half are not ranked at all.

## 3. Show it to members

Open `https://YOUR-JELLYFIN/KwickWrapped/Web/` while signed in and look at
your own first. When it looks right, tick **Show The KwickWrapped Button On
The Home Screen** on the plugin's page and save.

- Members then see a KwickWrapped button on Jellyfin's home screen in a web
  browser, and can come back to it any time. The page address above also
  works on its own, so you can post it.
- Each member only ever gets their own. Somebody with too little watched
  (under 5 hours or 10 plays by default) gets a short "quiet year" card
  instead of the full story.
- The button is added by slipping one small script into Jellyfin's own web
  page as it is served. No Jellyfin file is changed, and unticking the
  setting takes it away.

## 4. The TV recap (optional)

The Jellyfin apps on TVs (Android TV, Fire TV, Roku, Apple TV and the rest)
cannot show the cards, but every one of them can play a video. So the tool
can make each member a short full-HD video of their year, and the plugin
plays each member their own.

1. Install what the video maker needs: `pip install pillow numpy qrcode`,
   and ffmpeg so that typing `ffmpeg` in a terminal works.
2. From the `tool` folder:

   ```
   python make_videos.py
   ```

   It writes one video per account into `out/tv/YEAR/`, plus `everyone.mp4`
   (the whole server's year, shown to anybody without a video of their own)
   and `poster.jpg`. About ten seconds and 5 to 8 MB per account.
   `python make_videos.py --limit 3` makes just three so you can look first.
   A video is only made again when that account's numbers change.
3. On the plugin's page, under **On TVs**, press **Upload Videos**, select
   every file in `out/tv/YEAR/` and choose Open. Files already on the server
   are skipped, so it is safe to do again. (`python send.py --tv` does the
   same from the terminal.)
4. Tick **Show It On TVs** and save.

Members then find a library called **KwickWrapped** on their home screen
with one video in it, "Your KwickWrapped" and the year. Pressing play shows
each member their own. Unticking the setting takes the library away again.

The video ends with a QR code to the page with the full cards (set
`share_page` in `config.json` to send people somewhere else). The video
file names are a scramble of the account name, so the folder does not list
who is who.

Good to know:

- A member whose app cannot play the file as it is (Jellyfin has to convert
  it) is shown the shared "everyone" video, not their own.
- For the first few seconds after Jellyfin restarts, everybody gets the
  shared video.
- Once a member has watched it, Jellyfin drops it from their "Latest" row.
  It stays in the library.
- **Tell Members On Android TV** sends one on-screen message per member, the
  first time their Android TV app opens after the videos are ready. Other TV
  apps do not show such messages.

## Sharing

The cards have **Save Picture** and **Share**. Share offers the phone's own
share sheet, Copy Picture, the usual networks, and an **Our Community**
row with your Discord, Telegram and forum if you set them.

The name on the cards, the address printed on the saved picture and the
community links can be set in two places. What is typed on the plugin's
page wins; an empty box there uses what the data file carries (`brand`,
`site`, `discord`, `telegram`, `forum` in `config.json`); with neither, the
cards use your server's name and leave the rest out.

A **share link** (a web address that shows one member's picture to whoever
opens it) needs a separate companion site that is not part of this project.
Without one, members share the picture itself. The **Stats Key** on the
plugin's page is only for such a site; ignore it otherwise.

## Who has looked

The plugin's page says how many members have opened their Wrapped, how many
reached the end, how many saved or shared the picture and how many watched
the video. It never records what anyone watched, and administrators are not
counted.

## Try it before pulling your own data

`sample/kwickwrapped-sample.json` is a whole data file of made-up accounts
watching made-up titles. To see the plugin working:

1. Make a Jellyfin user named `sample`.
2. Upload `sample/kwickwrapped-sample.json` on the plugin's page.
3. Sign in as `sample` and open `/KwickWrapped/Web/`.

To look at the cards with no Jellyfin at all, serve this folder
(`python -m http.server 8000`) and open
`http://localhost:8000/web/preview.html`.

The sample is also the reference for the file's shape, if you want to make
one from something other than Tracearr.

## Settings in config.json

| Setting | What it does |
|:--|:--|
| `tracearr_url`, `tracearr_key` | Where your Tracearr is, and an API key for it |
| `tracearr_server` | The name Tracearr gives your Jellyfin server. Leave empty if it only watches one |
| `jellyfin_url`, `jellyfin_key` | Optional. Posters, matching accounts by id, and `send.py` |
| `timezone` | The time zone the year is counted in, such as `America/Chicago` |
| `brand`, `site` | The name on the cards, and the address printed on the saved picture |
| `discord`, `telegram`, `forum` | Community links for the Share panel. A whole address or just the invite code |
| `share_page` | Where the TV video's QR code points. Empty means the cards page on your Jellyfin |
| `min_play_seconds` | Plays shorter than this are not counted (120) |
| `min_hours`, `min_plays` | Below either, a member gets the short "quiet year" card (5 and 10) |
| `top_shows`, `top_movies` | How many of each are listed (5) |
| `fan_minutes` | How much of a show somebody must have watched to count toward its fan ranking (30) |
| `exclude_titles` | Titles to leave out of everybody's Wrapped |
| `device_names` | Names for apps the tool does not know, such as your own: `{"myapp": "My App"}` matches any app Tracearr calls something with "myapp" in it |

Time zones outside the United States need Python's time zone data on
Windows: `pip install tzdata`.

## What has been tested, and what has not

Tested, on Jellyfin 12.4:

- The plugin's own checks (`python tool/test_plugin.py`, 133 of them).
- On a real Jellyfin 12.4 test server: installing from a repository address,
  the settings page and both uploads, the cards page in a desktop browser,
  the TV library showing for an ordinary member, a member's own video
  playing in the web player, restarts, and the Android TV message (with a
  stand-in for the app, not a real television).
- The cards in desktop and phone browsers.

Not tested:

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
- `python tool/test_plugin.py` runs the built plugin on the test bench.
- `python tool/make_sample.py` writes the made-up sample again.

Raise the version in the plugin's `.csproj` (both lines) for every change
you publish, or Jellyfin will not see it as an update.

## Licence

GPL-3.0. See [LICENSE](LICENSE).

KwickWrapped is not part of, or endorsed by, Jellyfin or Tracearr.
