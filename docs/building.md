# Building it yourself

[Back to the README](../README.md)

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

## Licences

KwickWrapped is GPL-3.0, see [LICENSE](../LICENSE). The recap videos use the
Roboto typeface, which the plugin carries inside it. Roboto is under the
Apache License 2.0; its licence is in
`plugin/Jellyfin.Plugin.KwickWrapped/Video/Fonts/LICENSE-Roboto.txt`.

KwickWrapped is not part of, or endorsed by, Jellyfin, Tracearr or the
Playback Reporting plugin.
