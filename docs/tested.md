# What has been tested, and what has not

[Back to the README](../README.md)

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

- **A real change of year.** [When the year changes](new-year.md) is how the plugin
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
