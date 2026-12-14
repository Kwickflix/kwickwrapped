# Using Tracearr's history instead

[Back to the README](../README.md)

If you run [Tracearr](https://github.com/connorgallopo/Tracearr), it has
every play of the year already, so your first year can be exact even though
the plugin was only just installed. The tool reads the year out of Tracearr
and writes **one data file**, which you upload on the plugin's page. An
uploaded file is what members are shown from then on, in place of the
plugin's own count (**Where The Numbers Come From** on the plugin's page
changes that). The plugin never talks to Tracearr.

1. **Get the project and Python** as in step 1 of
   [making the videos on a computer](tv.md#making-the-videos-on-a-computer-instead). The data file needs only Python itself: no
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

## Settings in config.json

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
