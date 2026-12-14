# When the year changes

[Back to the README](../README.md)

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
  from before the plugin was installed (see [what the first year can show](how-it-works.md)). After that the plugin
  was already counting on New Year's Day, so the whole year is its own.
- **What starts again with a new year's cards:** the home-screen button
  comes back at full size for members who had shrunk it. **Who Has Looked**
  starts from nothing (last year's counts stay in their own file on the
  server). The TV library goes away until that year's videos are ready (the
  server makes them by itself, see [the TV recap](tv.md)), and when they are,
  last year's videos are removed from the server. The one-time Android TV
  message goes out again.
- **If you upload a file instead** ([the Tracearr way](tracearr.md)), the plugin
  never changes it and the nightly work stands aside. The file you uploaded
  stays until you upload another or press **Remove The Uploaded File**. So
  next December do one or the other, or members are still shown the old
  year. The plugin's page says which file is uploaded, and warns you when
  members are being shown an older year than the one being counted. The tool
  works on the current calendar year unless told otherwise:
  to make last year's finished file in January, name the year
  (`python pull.py 2026`, then `python compute.py 2026`).
