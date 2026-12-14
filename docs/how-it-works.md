# How it counts, and what members see

[Back to the README](../README.md)

## What the first year can show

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

## What members see, and what is private

- Members see a KwickWrapped button on Jellyfin's home screen in a web
  browser and the phone apps, and can come back to it any time. Pressing it
  opens their Wrapped on top of Jellyfin, with the home screen blurred
  behind it, so nobody leaves Jellyfin; closing it puts them back where they
  were. The cards page (`https://YOUR-JELLYFIN/KwickWrapped/Web/`) also works on its own, so you can post it.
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
