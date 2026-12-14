![KwickWrapped](plugin/art/kwickwrapped.png)

# KwickWrapped

A year in review for the members of your Jellyfin server. Add the plugin and
you are done: it counts what members watch and works each member's year out
by itself. No other program, no outside service, no website.

- **In a browser or the phone apps:** a set of cards. Hours watched, top
  shows and movies, biggest binge day, longest streak, when and where they
  watch, and how they rank. Members can save it as a picture and share it.
- **On TVs:** a short video of the same year, made by the server.
- **Private:** each member only ever gets their own, and nothing a member
  sees gives away how many members the server has.

![The recap video, made from the made-up sample data](docs/tv-slides.jpg)

## Install

Needs Jellyfin 12.4 or newer in the 12 line.

1. In Jellyfin's Dashboard open **Plugins**, then **Manage Repositories**,
   and add this address:

   ```
   https://raw.githubusercontent.com/Kwickflix/kwickwrapped/main/manifest.json
   ```

2. Install **KwickWrapped** from the catalogue and restart Jellyfin. The
   restart stops whatever members are watching, so pick a quiet time.
3. Open **Plugins**, then **KwickWrapped**, and press **Work It Out Now**.
4. Look at your own at `https://YOUR-JELLYFIN/KwickWrapped/Web/`.
5. When it looks right, tick **Show The KwickWrapped Button On The Home
   Screen** and save.

For TVs, also tick **Show It On TVs** and save. The server makes every
member's video by itself, and the page shows how far it has got.

The plugin counts exactly from the day it is installed. For the part of the
first year before that, it fills in from what your server already remembers.
In December and January it works the year out again every night.

## More

| Page | What is in it |
|:--|:--|
| [How it counts, and what members see](docs/how-it-works.md) | The first year, what is counted, privacy, sharing, who has looked |
| [When the year changes](docs/new-year.md) | What happens by itself each December and January, and what is left to you |
| [The TV recap](docs/tv.md) | How the videos are made, how long and how big, and freeing room on the server |
| [Using Tracearr's history](docs/tracearr.md) | Optional: an exact first year from Tracearr, and the tool's settings |
| [Try it with made-up data](docs/sample.md) | A sample file, to see it working before your own |
| [What has been tested](docs/tested.md) | And what has not |
| [Building it yourself](docs/building.md) | Only if you change the code |

## Licence

GPL-3.0. See [LICENSE](LICENSE). The recap videos use the Roboto typeface
(Apache License 2.0; its licence is in
`plugin/Jellyfin.Plugin.KwickWrapped/Video/Fonts/LICENSE-Roboto.txt`).

KwickWrapped is not part of, or endorsed by, Jellyfin, Tracearr or the
Playback Reporting plugin.
