# Try it before your own data

[Back to the README](../README.md)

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
