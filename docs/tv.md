# The TV recap

[Back to the README](../README.md)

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

## Making the videos on a computer instead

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

## Good to know, either way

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
