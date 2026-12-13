// Test bench for the built KwickWrapped plugin. Runs the real plugin dll on a small real web
// server (Kestrel, 127.0.0.1 only) with stand-ins for Jellyfin's sign-in and user list.
// It never prints an account name.
//
//   dotnet harness.dll <data file> <empty work folder> <folder with the master kwickwrapped.js/.css> [folder from tool/parity.py]

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Jellyfin.Plugin.KwickWrapped;
using Jellyfin.Plugin.KwickWrapped.Data;
using Jellyfin.Plugin.KwickWrapped.Services;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using Jellyfin.Plugin.KwickWrapped.Video;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

if (args.Length < 3)
{
    Console.WriteLine("usage: harness <data.json> <workdir> <web master dir>");
    return 2;
}

var dataFile = args[0];
var work = args[1];
var master = args[2];
// Optional: a folder holding one year of plays, and what the tool makes of them (tool/parity.py).
var sameDir = args.Length > 3 ? args[3] : null;
Directory.CreateDirectory(work);

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) { pass++; } else { fail++; }
    Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (ok || detail.Length == 0 ? "" : "   -> " + detail));
}

// ---------------------------------------------------------------- what is in the data file
// Any data file the tool made will do (your own in out/, or the made-up one in sample/), as long
// as at least two of its accounts carry a Jellyfin id.
var raw = File.ReadAllBytes(dataFile);
string? uidA = null, uidB = null, blockA = null, nameOnly = null, nameOnlyBlock = null;
int total = 0, full = 0, Y = 0;
var allNames = new List<string>();
var allBlocks = new Dictionary<string, string>();
var hostOf = new Dictionary<string, string>();
string Host(string key) => hostOf.TryGetValue(key, out var v) ? v : "";
using (var doc = JsonDocument.Parse(raw))
{
    Y = doc.RootElement.GetProperty("year").GetInt32();
    if (doc.RootElement.TryGetProperty("host", out var about) && about.ValueKind == JsonValueKind.Object)
    {
        foreach (var p in about.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String) { hostOf[p.Name] = p.Value.GetString() ?? ""; }
        }
    }

    foreach (var p in doc.RootElement.GetProperty("users").EnumerateObject())
    {
        total++;
        allNames.Add(p.Name);
        allBlocks[p.Name] = p.Value.GetRawText();
        if (p.Value.TryGetProperty("enough", out var e) && e.ValueKind == JsonValueKind.True) { full++; }
        var uid = p.Value.TryGetProperty("uid", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        if (!string.IsNullOrEmpty(uid))
        {
            if (uidA is null) { uidA = uid; blockA = p.Value.GetRawText(); }
            else if (uidB is null) { uidB = uid; }
        }
        else if (nameOnly is null) { nameOnly = p.Name; nameOnlyBlock = p.Value.GetRawText(); }
    }
}

Console.WriteLine($"data file: {Y}, {total} accounts, {full} with a full Wrapped");
if (uidA is null || uidB is null)
{
    Console.WriteLine("This data file has fewer than two accounts with a Jellyfin id, so the bench cannot use it. Use sample/kwickwrapped-sample.json.");
    return 2;
}

// ---------------------------------------------------------------- stand-ins for Jellyfin's own services
var paths = DispatchProxy.Create<IApplicationPaths, PathsStub>();
((PathsStub)(object)paths).Root = Path.Combine(work, "jf");
var xml = DispatchProxy.Create<IXmlSerializer, XmlStub>();
var users = DispatchProxy.Create<IUserManager, UsersStub>();
var host = DispatchProxy.Create<IServerApplicationHost, NullStub>();

// ================================================================= PART 1: the data store, on its own
{
    var p1 = DispatchProxy.Create<IApplicationPaths, PathsStub>();
    ((PathsStub)(object)p1).Root = Path.Combine(work, "store-only");
    var store = new WrappedStore(p1, NullLogger<WrappedStore>.Instance);
    var onDisk = Path.Combine(work, "store-only", "DataPath", "kwickwrapped", "data.json");

    Check("store: nothing loaded at first", store.Status().Contains("\"loaded\":false"));
    Check("store: no Wrapped for anyone at first", store.For(Guid.NewGuid(), "someone", "B", "S") is null);

    async Task<string?> Save(string text) => await store.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), CancellationToken.None);
    Check("store: refuses a file that is not JSON", (await Save("this is not json")) is not null);
    Check("store: refuses an empty object", (await Save("{}")) is not null);
    Check("store: refuses the wrong version", (await Save("{\"v\":2,\"year\":2026,\"users\":{\"a\":{}}}")) is not null);
    Check("store: refuses a file with no accounts", (await Save("{\"v\":1,\"year\":2026,\"users\":{}}")) is not null);
    Check("store: refuses a silly year", (await Save("{\"v\":1,\"year\":1999,\"users\":{\"a\":{}}}")) is not null);
    Check("store: refuses a file over the size limit", (await store.SaveAsync(new MemoryStream(new byte[WrappedStore.MaxBytes + 10]), CancellationToken.None)) is not null);
    Check("store: a refused file leaves nothing on disk", !File.Exists(onDisk));

    var saved = await store.SaveAsync(new MemoryStream(raw), CancellationToken.None);
    Check("store: accepts the data file", saved is null, saved ?? "");
    var status = store.Status();
    Check("store: status counts match the file", status.Contains($"\"accounts\":{total}") && status.Contains($"\"fullWrapped\":{full}") && status.Contains($"\"year\":{Y}"), status);
    Check("store: the name, site and links the data file carries are read",
        store.Host("brand") == Host("brand") && store.Host("site") == Host("site") && store.Host("discord") == Host("discord") && store.Host("nonsense") == "");

    int good = 0;
    foreach (var name in allNames)
    {
        var json = store.For(Guid.Empty, name.ToUpperInvariant(), "Test Brand", "site.example");
        if (json is null) { continue; }
        using var d = JsonDocument.Parse(json);
        var r = d.RootElement;
        if (r.GetProperty("me").GetRawText() == allBlocks[name] && !r.TryGetProperty("users", out _) && r.GetProperty("options").GetProperty("brand").GetString() == "Test Brand")
        {
            good++;
        }
    }

    Check($"store: every account gets back exactly its own part ({good} of {total})", good == total);
    Check("store: finds a member by Jellyfin id", uidA is not null && store.For(Guid.Parse(uidA), null, "B", "S") is not null);
    Check("store: a stranger gets nothing", store.For(Guid.NewGuid(), "no-such-account-zzz", "B", "S") is null);

    var again = new WrappedStore(p1, NullLogger<WrappedStore>.Instance);
    Check("store: the file is still there after a restart", again.Status().Contains($"\"accounts\":{total}"));

    // The name, site and links a data file can carry (the tool writes them from its config.json).
    var p2 = DispatchProxy.Create<IApplicationPaths, PathsStub>();
    ((PathsStub)(object)p2).Root = Path.Combine(work, "host-only");
    var named = new WrappedStore(p2, NullLogger<WrappedStore>.Instance);
    var withHost = "{\"v\":1,\"year\":2026,\"host\":{\"brand\":\" Made Up Name \",\"site\":\"example.org\",\"discord\":\"aBc123\",\"number\":5,\"long\":\""
        + new string('x', 400) + "\"},\"users\":{\"a\":{\"enough\":false}}}";
    var hostSaved = await named.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes(withHost)), CancellationToken.None);
    Check("store: reads the name, site and links a data file carries; ignores what is not short text",
        hostSaved is null && named.Host("brand") == "Made Up Name" && named.Host("site") == "example.org" && named.Host("discord") == "aBc123"
        && named.Host("number") == "" && named.Host("long") == "" && named.Host("telegram") == "", hostSaved ?? named.Host("brand"));
    Check("store: the cards use the data file's name when the settings have none, and the settings' when they do",
        Names.Brand(new Jellyfin.Plugin.KwickWrapped.Configuration.PluginConfiguration(), named, null) == "Made Up Name"
        && Names.Brand(new Jellyfin.Plugin.KwickWrapped.Configuration.PluginConfiguration { Brand = "Typed" }, named, null) == "Typed"
        && Names.Brand(null, store, null) == (Host("brand").Length > 0 ? Host("brand") : "Jellyfin")
        && Names.Community("discord", null, named) == "https://discord.gg/aBc123" && Names.Site(null, named) == "example.org");

    File.WriteAllText(onDisk, "{ broken");
    var broken = new WrappedStore(p1, NullLogger<WrappedStore>.Instance);
    Check("store: a damaged file acts as nothing loaded (no crash)", broken.Status().Contains("\"loaded\":false") && broken.For(Guid.Empty, allNames[0], "B", "S") is null);
}

// ================================================================= PART 2: the plugin on a real web server
var webDir = Path.Combine(work, "web");
Directory.CreateDirectory(webDir);
var original = "<!DOCTYPE html><html class=\"preload\"><head><meta charset=\"utf-8\"><title>Jellyfin</title>"
    + "<!-- " + new string('x', 3000) + " --></head><body dir=\"ltr\"><div id=\"reactRoot\"><div class=\"splashLogo\"></div></div>"
    + "<script defer=\"defer\" src=\"main.jellyfin.bundle.js?abc\"></script></body></html>";
File.WriteAllText(Path.Combine(webDir, "index.html"), original, new UTF8Encoding(false));
var mainJs = "/* main */\n" + string.Concat(Enumerable.Repeat("console.log('jellyfin web');\n", 300));
File.WriteAllText(Path.Combine(webDir, "main.js"), mainJs, new UTF8Encoding(false));

var plugin = new Plugin(paths, xml);
Check("plugin: starts with the home button switched off", plugin.Configuration.ShowButton == false);
Check("plugin: starts with the TV recap switched off and no name, site or links of its own",
    !plugin.Configuration.ShowOnTv && !plugin.Configuration.TvTell && plugin.Configuration.Brand == "" && plugin.Configuration.Site == ""
    && plugin.Configuration.Discord == "" && plugin.Configuration.Telegram == "" && plugin.Configuration.Forum == "");
Check("plugin: lists its settings page", plugin.GetPages().Any(pg => typeof(Plugin).Assembly.GetManifestResourceStream(pg.EmbeddedResourcePath) is not null));
{
    // The maker's name on the settings page is a link to the Kwickflix store (asked for 2026-12-12;
    // Jellyfin's own plugin page prints the developer's name as plain text and cannot link it).
    using var pageStream = typeof(Plugin).Assembly.GetManifestResourceStream(plugin.GetPages().First().EmbeddedResourcePath)!;
    var pageHtml = new StreamReader(pageStream, Encoding.UTF8).ReadToEnd();
    var madeBy = System.Text.RegularExpressions.Regex.Match(pageHtml, "<a ([^>]*)>Kwickflix</a>");
    Check("plugin: the settings page links the maker's name to the Kwickflix store, and opens it apart from the dashboard",
        madeBy.Success && madeBy.Groups[1].Value.Contains("href=\"https://kwickflix.shop/\"") && madeBy.Groups[1].Value.Contains("target=\"_blank\"")
        && madeBy.Groups[1].Value.Contains("rel=\"noopener noreferrer\""), madeBy.Value);
    // The page has a place, hidden until needed, for the note that members are still being
    // shown an older year (the wording itself is tried in a browser, not here).
    Check("plugin: the settings page has the older-year note, hidden until it is needed",
        pageHtml.Contains("<p id=\"kwwOldYear\" style=\"display:none\"></p>") && pageHtml.Contains("function oldYearText(s, c)"));
    // Under the Upload button the page says which file is uploaded right now.
    Check("plugin: the settings page says which file is uploaded now",
        pageHtml.Contains("id=\"kwwUploadNow\"") && pageHtml.Contains("function uploadNowText(s)"));
}

// Which year a Wrapped is for: the calendar year, except that January still belongs to the year
// that just ended. The settings page, Work It Out Now and the nightly task all go by this.
Check("year: January still belongs to the year that just ended, and February starts the new one",
    BuildService.SeasonYear(new DateTime(2026, 12, 31, 23, 59, 0)) == 2026
    && BuildService.SeasonYear(new DateTime(2027, 1, 1, 0, 0, 0)) == 2026
    && BuildService.SeasonYear(new DateTime(2027, 1, 31, 23, 59, 0)) == 2026
    && BuildService.SeasonYear(new DateTime(2027, 2, 1, 0, 0, 0)) == 2027
    && BuildService.SeasonYear(new DateTime(2027, 11, 30, 12, 0, 0)) == 2027);
// When a Wrapped is due: December and the January after it. The nightly work runs in those
// months, and the settings page warns in them when members are still shown an older year.
Check("year: a Wrapped is due in December and January, and in no other month",
    BuildService.InSeason(new DateTime(2026, 12, 1, 0, 0, 0)) && BuildService.InSeason(new DateTime(2027, 1, 31, 23, 59, 0))
    && !BuildService.InSeason(new DateTime(2027, 2, 1, 0, 0, 0)) && !BuildService.InSeason(new DateTime(2027, 11, 30, 23, 59, 0))
    && Enumerable.Range(1, 12).Count(m => BuildService.InSeason(new DateTime(2027, m, 15))) == 2);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = work, EnvironmentName = "Production" });
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders();
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(users);
// The TV recap needs Jellyfin's library, sessions and files. Here they are empty stand-ins that
// never finish starting, so the plugin never tries to make a library: that part needs a real Jellyfin.
builder.Services.AddSingleton(host);
builder.Services.AddSingleton(DispatchProxy.Create<ILibraryManager, NullStub>());
builder.Services.AddSingleton(DispatchProxy.Create<ISessionManager, NullStub>());
builder.Services.AddSingleton(DispatchProxy.Create<IFileSystem, NullStub>());
// Counting on the server asks Jellyfin what each member has played; here Jellyfin remembers nothing.
builder.Services.AddSingleton(DispatchProxy.Create<IUserDataManager, NullStub>());
// Making the TV videos asks Jellyfin where its ffmpeg is. Here it has none until a test names one.
var encoder = DispatchProxy.Create<IMediaEncoder, EncoderStub>();
builder.Services.AddSingleton(encoder);
builder.Services.AddResponseCompression();
builder.Services.AddControllers().AddApplicationPart(typeof(Plugin).Assembly);
builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", null);
builder.Services.AddAuthorization(o => o.AddPolicy(Policies.RequiresElevation, p => p.RequireRole("Administrator")));
// The plugin's own registration code, exactly as Jellyfin calls it.
new PluginServiceRegistrator().RegisterServices(builder.Services, host);

var app = builder.Build();
app.UseResponseCompression();
var web = new PhysicalFileProvider(webDir);
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = web, RequestPath = "/web" });
app.UseStaticFiles(new StaticFileOptions { FileProvider = web, RequestPath = "/web" });
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
await app.StartAsync();
var address = app.Urls.First();

using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None }) { BaseAddress = new Uri(address) };

async Task<(HttpResponseMessage R, byte[] Body)> Send(HttpMethod method, string path, Action<HttpRequestMessage>? prep = null, HttpContent? content = null)
{
    var req = new HttpRequestMessage(method, path) { Content = content };
    prep?.Invoke(req);
    var r = await http.SendAsync(req);
    return (r, await r.Content.ReadAsByteArrayAsync());
}

string Gunzip(byte[] b)
{
    using var z = new GZipStream(new MemoryStream(b), CompressionMode.Decompress);
    using var o = new MemoryStream();
    z.CopyTo(o);
    return Encoding.UTF8.GetString(o.ToArray());
}

var tag = "<!-- KwickWrapped --><script defer src=\"../KwickWrapped/Web/inject.js?v=" + Plugin.AssetVersion + "\"></script>\n";
var expected = original.Insert(original.LastIndexOf("</body>", StringComparison.Ordinal), tag);
bool IsInjected((HttpResponseMessage R, byte[] Body) x) =>
    x.R.StatusCode == HttpStatusCode.OK
    && Encoding.UTF8.GetString(x.Body) == expected
    && x.R.Content.Headers.ContentLength == x.Body.Length
    && x.R.Headers.ETag is null
    && !x.R.Content.Headers.ContentEncoding.Any();

// ---- button OFF: Jellyfin's page must go out untouched
var off = await Send(HttpMethod.Get, "/web/index.html");
var etag = off.R.Headers.ETag?.ToString();
Check("button off: the page goes out exactly as it is on disk", off.R.StatusCode == HttpStatusCode.OK && Encoding.UTF8.GetString(off.Body) == original && etag is not null);
var offGz = await Send(HttpMethod.Get, "/web/index.html", r => r.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip"));
Check("button off: compression still works as before", offGz.R.Content.Headers.ContentEncoding.Contains("gzip") && Gunzip(offGz.Body) == original);
var off304 = await Send(HttpMethod.Get, "/web/index.html", r => r.Headers.TryAddWithoutValidation("If-None-Match", etag));
Check("button off: browser caching still works as before (304)", off304.R.StatusCode == HttpStatusCode.NotModified);

// ---- button ON
plugin.Configuration.ShowButton = true;
var on = await Send(HttpMethod.Get, "/web/index.html");
Check("button on: one script tag added just before </body>, nothing else changed", IsInjected(on), $"status {(int)on.R.StatusCode}, {on.Body.Length} bytes");
Check("button on: page marked no-cache", (on.R.Headers.CacheControl?.NoCache ?? false));
Check("button on: works on /web/ too", IsInjected(await Send(HttpMethod.Get, "/web/")));
var bare = await Send(HttpMethod.Get, "/web");
Check("button on: /web still redirects as before", (int)bare.R.StatusCode is 301 or 302 or 307 or 308, $"status {(int)bare.R.StatusCode}");
Check("button on: works when the browser asks for a compressed page", IsInjected(await Send(HttpMethod.Get, "/web/index.html", r => r.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, br"))));
Check("button on: works when the browser has an old copy cached", IsInjected(await Send(HttpMethod.Get, "/web/index.html", r => r.Headers.TryAddWithoutValidation("If-None-Match", etag))));
Check("button on: works when part of the page is asked for", IsInjected(await Send(HttpMethod.Get, "/web/index.html", r => r.Headers.TryAddWithoutValidation("Range", "bytes=0-9"))));
Check("button on: works with a query on the address", IsInjected(await Send(HttpMethod.Get, "/web/index.html?v=123")));
var js = await Send(HttpMethod.Get, "/web/main.js", r => r.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip"));
Check("button on: other files are left alone (and still compressed)", js.R.StatusCode == HttpStatusCode.OK && js.R.Content.Headers.ContentEncoding.Contains("gzip") && Gunzip(js.Body) == mainJs);
var missing = await Send(HttpMethod.Get, "/web/nope/index.html");
Check("button on: a missing page is still a plain 404", missing.R.StatusCode == HttpStatusCode.NotFound);
var head = await Send(HttpMethod.Head, "/web/index.html");
Check("button on: non-GET requests are left alone", head.R.StatusCode == HttpStatusCode.OK && head.Body.Length == 0);
var many = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Send(HttpMethod.Get, "/web/index.html")));
Check("button on: 40 requests at once all come back right", many.All(IsInjected));

// a page that already carries the tag must not get a second one
File.WriteAllText(Path.Combine(webDir, "index.html"), expected, new UTF8Encoding(false));
var twice = await Send(HttpMethod.Get, "/web/index.html");
Check("button on: never adds the tag twice", Encoding.UTF8.GetString(twice.Body) == expected);
// a page with no </body> goes out untouched
var odd = "<html><head></head><p>no closing tag here";
File.WriteAllText(Path.Combine(webDir, "index.html"), odd, new UTF8Encoding(false));
var oddR = await Send(HttpMethod.Get, "/web/index.html");
Check("button on: an unusual page goes out untouched", oddR.R.StatusCode == HttpStatusCode.OK && Encoding.UTF8.GetString(oddR.Body) == odd && oddR.R.Content.Headers.ContentLength == oddR.Body.Length);
File.WriteAllText(Path.Combine(webDir, "index.html"), original, new UTF8Encoding(false));

plugin.Configuration.ShowButton = false;
var offAgain = await Send(HttpMethod.Get, "/web/index.html");
Check("button switched back off: page is untouched again, no restart needed", Encoding.UTF8.GetString(offAgain.Body) == original);

// ---- the plugin's own addresses
void AsUser(HttpRequestMessage r, string id) => r.Headers.TryAddWithoutValidation("X-Test-User", id);
void AsAdmin(HttpRequestMessage r, string? id = null)
{
    r.Headers.TryAddWithoutValidation("X-Test-Admin", "1");
    if (id is not null) { r.Headers.TryAddWithoutValidation("X-Test-User", id); }
}

var noSlash = await Send(HttpMethod.Get, "/KwickWrapped/Web?embed=1");
Check("page: /KwickWrapped/Web sends the browser on to /KwickWrapped/Web/", noSlash.R.StatusCode == HttpStatusCode.Redirect && noSlash.R.Headers.Location?.ToString() == "Web/?embed=1", noSlash.R.Headers.Location?.ToString() ?? $"status {(int)noSlash.R.StatusCode}");
var page = await Send(HttpMethod.Get, "/KwickWrapped/Web/");
Check("page: the member page loads without a sign-in", page.R.StatusCode == HttpStatusCode.OK && page.R.Content.Headers.ContentType?.MediaType == "text/html" && Encoding.UTF8.GetString(page.Body).Contains("kwickwrapped.js"));
Check("page: the member page holds no member data", !Encoding.UTF8.GetString(page.Body).Contains(uidA!));
// Opened from the home-screen button the page is see-through, so Jellyfin shows from behind it.
Check("page: inside Jellyfin's pop-up the member page is see-through",
    Encoding.UTF8.GetString(page.Body).Contains("html.is-embed,html.is-embed body{background:transparent;}"));
foreach (var (file, type) in new[] { ("kwickwrapped.js", "text/javascript"), ("kwickwrapped.css", "text/css") })
{
    var f = await Send(HttpMethod.Get, "/KwickWrapped/Web/" + file);
    Check($"page: {file} is served and is the current master copy", f.R.StatusCode == HttpStatusCode.OK && f.R.Content.Headers.ContentType?.MediaType == type && f.Body.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(master, file))));
}

// browsers must never keep an old build's cards: every file carries a build stamp and is re-checked
var first = await Send(HttpMethod.Get, "/KwickWrapped/Web/kwickwrapped.js?v=1.0.0");
var stamp = first.R.Headers.ETag?.ToString();
Check("page: files carry a build stamp and are re-checked each visit", stamp is not null && (first.R.Headers.CacheControl?.NoCache ?? false), $"etag {stamp}, cache {first.R.Headers.CacheControl}");
var again304 = await Send(HttpMethod.Get, "/KwickWrapped/Web/kwickwrapped.js?v=1.0.0", r => r.Headers.TryAddWithoutValidation("If-None-Match", stamp));
Check("page: an unchanged file is answered with a tiny 'unchanged' reply", again304.R.StatusCode == HttpStatusCode.NotModified && again304.Body.Length == 0, $"status {(int)again304.R.StatusCode}");
var stale = await Send(HttpMethod.Get, "/KwickWrapped/Web/kwickwrapped.js?v=1.0.0", r => r.Headers.TryAddWithoutValidation("If-None-Match", "\"an-older-build\""));
Check("page: a browser holding an older build gets the new file", stale.R.StatusCode == HttpStatusCode.OK && stale.Body.Length == first.Body.Length);

var inj = await Send(HttpMethod.Get, "/KwickWrapped/Web/inject.js?v=1.0.0");
Check("page: the home-button script is served", inj.R.StatusCode == HttpStatusCode.OK && inj.R.Content.Headers.ContentType?.MediaType == "text/javascript" && inj.Body.Length > 500);
{
    // The button opens the Wrapped on top of Jellyfin, blurred behind, and never sends the
    // member to another page.
    var script = Encoding.UTF8.GetString(inj.Body);
    Check("page: the home button opens the Wrapped over Jellyfin, blurred behind, and never leaves it",
        script.Contains("backdrop-filter:blur(") && script.Contains("KwickWrapped/Web/?embed=1")
        && !script.Contains("location.href") && !script.Contains("location.assign") && !script.Contains("location.replace") && !script.Contains("window.open"));
}
foreach (var bad in new[] { "/KwickWrapped/Web/secret.txt", "/KwickWrapped/Web/..%2FPlugin.cs", "/KwickWrapped/Web/Configuration/configPage.html", "/KwickWrapped/Web/index.html/extra" })
{
    var b = await Send(HttpMethod.Get, bad);
    Check($"page: anything not on the list is not found ({bad.Split('/').Last()})", b.R.StatusCode == HttpStatusCode.NotFound, $"status {(int)b.R.StatusCode}");
}

// before any upload
Check("data: Me needs a sign-in", (await Send(HttpMethod.Get, "/KwickWrapped/Me")).R.StatusCode == HttpStatusCode.Unauthorized);
Check("data: Me is 'nothing yet' before a file is uploaded", (await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.NotFound);
Check("admin: Status needs a sign-in", (await Send(HttpMethod.Get, "/KwickWrapped/Status")).R.StatusCode == HttpStatusCode.Unauthorized);
Check("admin: Status is refused to an ordinary member", (await Send(HttpMethod.Get, "/KwickWrapped/Status", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden);
var st0 = await Send(HttpMethod.Get, "/KwickWrapped/Status", r => AsAdmin(r));
Check("admin: Status says nothing is loaded yet", st0.R.StatusCode == HttpStatusCode.OK && Encoding.UTF8.GetString(st0.Body).Contains("\"loaded\":false"));

// uploads
Check("admin: upload needs a sign-in", (await Send(HttpMethod.Post, "/KwickWrapped/Data", null, new ByteArrayContent(raw))).R.StatusCode == HttpStatusCode.Unauthorized);
Check("admin: upload is refused to an ordinary member", (await Send(HttpMethod.Post, "/KwickWrapped/Data", r => AsUser(r, uidA!), new ByteArrayContent(raw))).R.StatusCode == HttpStatusCode.Forbidden);
Check("data: still nothing loaded after the refused uploads", (await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.NotFound);
var junk = await Send(HttpMethod.Post, "/KwickWrapped/Data", r => AsAdmin(r), new StringContent("not a data file"));
Check("admin: a wrong file is refused with a plain message", junk.R.StatusCode == HttpStatusCode.BadRequest && Encoding.UTF8.GetString(junk.Body).Contains("not a KwickWrapped data file"));
var up = await Send(HttpMethod.Post, "/KwickWrapped/Data", r => AsAdmin(r), new ByteArrayContent(raw));
Check("admin: the real data file uploads", up.R.StatusCode == HttpStatusCode.OK && Encoding.UTF8.GetString(up.Body).Contains($"\"accounts\":{total}"), Encoding.UTF8.GetString(up.Body));
Check("admin: the file landed in Jellyfin's data folder, not the plugins folder", File.Exists(Path.Combine(work, "jf", "DataPath", "kwickwrapped", "data.json")));

// a member reads their own
var me = await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, uidA!));
var meText = Encoding.UTF8.GetString(me.Body);
bool meOk = false, namesOk = false, linksOk = false;
if (me.R.StatusCode == HttpStatusCode.OK)
{
    using var d = JsonDocument.Parse(meText);
    var r = d.RootElement;
    var o = r.GetProperty("options");
    meOk = r.GetProperty("me").GetRawText() == blockA
        && r.GetProperty("community").ValueKind == JsonValueKind.Object
        && r.GetProperty("year").GetInt32() == Y
        && !r.TryGetProperty("users", out _);
    // Nothing is typed on the settings page yet, so the names come from the data file, and
    // "Jellyfin" when the file does not say (the stand-in server has no name of its own).
    namesOk = o.GetProperty("brand").GetString() == (Host("brand").Length > 0 ? Host("brand") : "Jellyfin")
        && o.GetProperty("site").GetString() == Host("site");
    linksOk = o.GetProperty("discord").GetString() == Share.Link("discord", Host("discord"))
        && o.GetProperty("telegram").GetString() == Share.Link("telegram", Host("telegram"))
        && o.GetProperty("forum").GetString() == Share.Link("forum", Host("forum"))
        && o.GetProperty("shareLink").GetString() == "";
}

Check("data: a signed-in member gets their own Wrapped", meOk, $"status {(int)me.R.StatusCode}");
Check("data: it holds nobody else's", uidB is not null && !meText.Contains(uidB!));
Check("data: it is never cached", me.R.Headers.CacheControl?.NoStore ?? false);
Check("data: it carries no member total", !meText.Contains("\"members\"") && !meText.Contains("\"of\"") && !meText.Contains("\"fans\""));
Check("names: with nothing typed in the settings, the cards use the data file's name and site", namesOk);
Check("share: the data file's community links come with it, and no share link before a companion site holds the Stats Key", linksOk);
Check("data: a member Jellyfin knows but the file does not gets 'nothing'", (await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, Guid.NewGuid().ToString("N")))).R.StatusCode == HttpStatusCode.NotFound);
Check("data: an API key (admin, but no member) gets no Wrapped", (await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsAdmin(r))).R.StatusCode == HttpStatusCode.Unauthorized);

// by name, when the file has no Jellyfin id for the account
if (nameOnly is not null)
{
    try
    {
        var userType = typeof(IUserManager).GetMethod("GetUserById", new[] { typeof(Guid) })!.ReturnType;
        var fake = Activator.CreateInstance(userType, nameOnly.ToUpperInvariant(), "a", "b");
        ((UsersStub)(object)users).Lookup = _ => fake;
        var byName = await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, Guid.NewGuid().ToString("N")));
        bool ok = false;
        if (byName.R.StatusCode == HttpStatusCode.OK)
        {
            using var d = JsonDocument.Parse(byName.Body);
            ok = d.RootElement.GetProperty("me").GetRawText() == nameOnlyBlock;
        }

        Check("data: an account with no id in the file is matched by its Jellyfin name (any capitals)", ok, $"status {(int)byName.R.StatusCode}");
        ((UsersStub)(object)users).Lookup = null;
    }
    catch (Exception ex)
    {
        Console.WriteLine("SKIP  match-by-name through the web address (could not make a stand-in user: " + ex.GetType().Name + ")");
    }
}

// ---- who has looked: opened, how far, saved. Never anything a member watched.
{
    StringContent Ev(string json) => new(json, Encoding.UTF8, "application/json");
    async Task<HttpStatusCode> Tell(string uid, string json, bool admin = false) =>
        (await Send(HttpMethod.Post, "/KwickWrapped/Event", r => { AsUser(r, uid); if (admin) { r.Headers.TryAddWithoutValidation("X-Test-Admin", "1"); } }, Ev(json))).R.StatusCode;
    void WithKey(HttpRequestMessage r, string k) => r.Headers.TryAddWithoutValidation("X-KwickWrapped-Key", k);

    Check("counts: reporting in needs a sign-in", (await Send(HttpMethod.Post, "/KwickWrapped/Event", null, Ev("{\"e\":\"open\"}"))).R.StatusCode == HttpStatusCode.Unauthorized);
    Check("counts: the totals need a sign-in", (await Send(HttpMethod.Get, "/KwickWrapped/Stats")).R.StatusCode == HttpStatusCode.Unauthorized);
    Check("counts: the totals are refused to an ordinary member", (await Send(HttpMethod.Get, "/KwickWrapped/Stats", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden);
    var s0 = await Send(HttpMethod.Get, "/KwickWrapped/Stats", r => AsAdmin(r));
    string key = "";
    bool s0Ok = false;
    if (s0.R.StatusCode == HttpStatusCode.OK)
    {
        using var d = JsonDocument.Parse(s0.Body);
        key = d.RootElement.GetProperty("key").GetString() ?? "";
        s0Ok = key.Length == 48 && key.All(Uri.IsHexDigit) && d.RootElement.GetProperty("loaded").GetBoolean() && d.RootElement.GetProperty("viewers").GetInt32() == 0;
    }

    Check("counts: the dashboard gets a Stats Key, and nobody has looked yet", s0Ok, $"status {(int)s0.R.StatusCode}");
    Check("counts: the Stats Key stays the same", Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Stats", r => AsAdmin(r))).Body).Contains(key) && plugin.Configuration.StatsKey == key);
    Check("counts: the companion site's feed is refused with no key", (await Send(HttpMethod.Get, "/KwickWrapped/StatsFeed")).R.StatusCode == HttpStatusCode.Unauthorized);
    Check("counts: the companion site's feed is refused with a wrong key", (await Send(HttpMethod.Get, "/KwickWrapped/StatsFeed", r => WithKey(r, new string('a', 48)))).R.StatusCode == HttpStatusCode.Unauthorized);
    Check("counts: the companion site's feed is refused with part of the key", (await Send(HttpMethod.Get, "/KwickWrapped/StatsFeed", r => WithKey(r, key[..40]))).R.StatusCode == HttpStatusCode.Unauthorized);
    Check("counts: a member's sign-in does not open the companion site's feed", (await Send(HttpMethod.Get, "/KwickWrapped/StatsFeed", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Unauthorized);

    Check("counts: an open is taken with an empty reply", await Tell(uidA!, "{\"e\":\"open\",\"of\":14}") == HttpStatusCode.NoContent);
    foreach (var json in new[]
    {
        "{\"e\":\"card\",\"i\":2,\"of\":14,\"id\":\"hours\"}", "{\"e\":\"card\",\"i\":6,\"of\":14,\"id\":\"binge\"}", "{\"e\":\"card\",\"i\":4,\"of\":14,\"id\":\"show1\"}",
        "{\"e\":\"card\",\"i\":13,\"of\":14,\"id\":\"end\"}", "{\"e\":\"save\"}", "{\"e\":\"shared\"}", "{\"e\":\"replay\"}", "{\"e\":\"open\",\"of\":14}",
        "{\"e\":\"card\",\"i\":999,\"of\":999,\"id\":\"x\"}"
    })
    {
        await Tell(uidA!, json);
    }

    // Things that must not be counted, and must not upset the server either.
    var replies = new List<HttpStatusCode>
    {
        await Tell(uidA!, "not json"), await Tell(uidA!, "{\"e\":5}"), await Tell(uidA!, "[1,2]"), await Tell(uidA!, "{\"e\":\"explode\"}"),
        await Tell(uidA!, "{\"e\":\"open\",\"pad\":\"" + new string('x', 6000) + "\"}"),
        await Tell(Guid.NewGuid().ToString("N"), "{\"e\":\"open\"}"),
        await Tell(uidB!, "{\"e\":\"open\"}", admin: true),
        (await Send(HttpMethod.Post, "/KwickWrapped/Event", r => AsAdmin(r), Ev("{\"e\":\"open\"}"))).R.StatusCode
    };
    Check("counts: junk, a stranger and an administrator get a plain reply, never an error page", replies.All(c => (int)c < 500), string.Join(",", replies.Select(c => (int)c)));

    var feed = await Send(HttpMethod.Get, "/KwickWrapped/StatsFeed", r => WithKey(r, key));
    var feedText = Encoding.UTF8.GetString(feed.Body);
    bool feedOk = false;
    int feedAccounts = -1;
    if (feed.R.StatusCode == HttpStatusCode.OK)
    {
        using var d = JsonDocument.Parse(feedText);
        var accounts = d.RootElement.GetProperty("accounts");
        feedAccounts = accounts.GetArrayLength();
        if (feedAccounts == 1)
        {
            var a = accounts[0];
            var w = a.GetProperty("web");
            feedOk = d.RootElement.GetProperty("v").GetInt32() == 1 && d.RootElement.GetProperty("year").GetInt32() == Y
                && a.GetProperty("uid").GetString() == Guid.Parse(uidA!).ToString("N")
                && w.GetProperty("opens").GetInt32() == 2 && w.GetProperty("far").GetInt32() == 13 && w.GetProperty("of").GetInt32() == 14
                && w.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.String
                && w.GetProperty("saves").GetInt32() == 1 && w.GetProperty("shares").GetInt32() == 1 && w.GetProperty("replays").GetInt32() == 1
                && w.GetProperty("first").GetString()!.EndsWith('Z') && !a.TryGetProperty("tv", out _);
        }
    }

    Check("counts: with the key, a companion site gets the one member who looked: 2 opens, card 13 of 14, finished, saved, shared", feedOk, $"status {(int)feed.R.StatusCode}, {feedAccounts} accounts");
    Check("counts: the stranger, the administrator and the junk were not counted", feedAccounts == 1);
    Check("counts: the feed holds nothing anyone watched", !feedText.Contains("top_shows") && !feedText.Contains("\"hours\"") && !feedText.Contains("title") && !feedText.Contains("\"plays\"") && !feedText.Contains("\"me\""));
    Check("counts: the feed is never cached", feed.R.Headers.CacheControl?.NoStore ?? false);
    var s1Text = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Stats", r => AsAdmin(r))).Body);
    Check("counts: the dashboard now says one viewer, one finished, one saved", s1Text.Contains("\"viewers\":1") && s1Text.Contains("\"finished\":1") && s1Text.Contains("\"saved\":1") && s1Text.Contains("\"shared\":1"), s1Text.Replace(key, "(key)"));

    var live = app.Services.GetRequiredService<StatsStore>();
    live.Flush();
    var statsFile = Path.Combine(work, "jf", "DataPath", "kwickwrapped", $"stats-{Y}.json");
    Check("counts: saved in Jellyfin's data folder", File.Exists(statsFile) && !File.ReadAllText(statsFile).Contains("top_shows"));
    using (var after = new StatsStore(paths, NullLogger<StatsStore>.Instance))
    {
        Check("counts: still there after a restart", after.Totals(Y) is { Viewers: 1, Finished: 1, Saved: 1 });
    }

    var p3 = DispatchProxy.Create<IApplicationPaths, PathsStub>();
    ((PathsStub)(object)p3).Root = Path.Combine(work, "counts-only");
    using (var alone = new StatsStore(p3, NullLogger<StatsStore>.Instance))
    {
        var who = Guid.NewGuid();
        int counted = 0;
        for (int n = 0; n < 500; n++) { if (alone.Record(2026, who, "someone", "web", "open")) { counted++; } }
        Check("counts: a flood from one account is cut off", counted == StatsStore.MaxPerHour, $"{counted}");
        Check("counts: nonsense is refused", !alone.Record(2026, Guid.Empty, "x", "web", "open") && !alone.Record(1999, Guid.NewGuid(), "x", "web", "open")
            && !alone.Record(2026, Guid.NewGuid(), "x", "desk", "open") && !alone.Record(2026, Guid.NewGuid(), "x", "web", "explode"));
        Check("counts: a TV play is kept apart from the cards", alone.Record(2026, Guid.NewGuid(), "tvfan", "tv", "open") && alone.Totals(2026).Tv == 1 && alone.Feed(2026).Contains("\"tv\":{"));
        Directory.CreateDirectory(Path.Combine(work, "counts-only", "DataPath", "kwickwrapped"));
        File.WriteAllText(Path.Combine(work, "counts-only", "DataPath", "kwickwrapped", "stats-2027.json"), "{ this is not json");
        Check("counts: a damaged counts file starts afresh (no crash)", alone.Totals(2027).Viewers == 0 && alone.Record(2027, who, "someone", "web", "open"));
    }
}

// ---- Share Your Wrapped: community links from the settings, a share link on a companion site, where shares went.
{
    const string SitePage = "https://members.example.org/wrapped.php?s=";
    StringContent Ev(string json) => new(json, Encoding.UTF8, "application/json");
    async Task<JsonElement?> Options(Action<HttpRequestMessage> who)
    {
        var res = await Send(HttpMethod.Get, "/KwickWrapped/Me", who);
        if (res.R.StatusCode != HttpStatusCode.OK) { return null; }
        using var d = JsonDocument.Parse(res.Body);
        return d.RootElement.GetProperty("options").Clone();
    }

    string key = plugin.Configuration.StatsKey;
    var idA = Guid.Parse(uidA!);

    // What is typed into a community box becomes a link (a companion site uses the same rule).
    Check("share: a Discord code becomes its link", Share.Link("discord", "aBc123XyZ") == "https://discord.gg/aBc123XyZ");
    Check("share: an address with no https is completed, http becomes https", Share.Link("discord", " discord.gg/abc ") == "https://discord.gg/abc" && Share.Link("discord", "http://discord.gg/abc") == "https://discord.gg/abc");
    Check("share: a Telegram invite code and a Telegram name", Share.Link("telegram", "+AbCdEf123456") == "https://t.me/+AbCdEf123456" && Share.Link("telegram", "@some_chat") == "https://t.me/some_chat");
    Check("share: the forum address, and an empty box", Share.Link("forum", "members.example.org/forums") == "https://members.example.org/forums" && Share.Link("forum", "") == "" && Share.Link("forum", null) == "");
    Check("share: a bare word, a script address, quote marks and spaces are all refused",
        Share.Link("forum", "justaword") == "" && Share.Link("discord", "javascript:alert(1)") == "" && Share.Link("discord", "https://x.example/\"><script>") == "" && Share.Link("telegram", "two words") == "");

    // The letters of a share link. The fixed value was worked out separately (Python), so a
    // companion site written to the same rule is known to agree with the plugin.
    Check("share: the link's letters match the rule (fixed check value)",
        Share.Code(new string('k', 48), 2026, Guid.Parse("0123456789abcdef0123456789abcdef")) == "773d0be016b33e5d0ae3c69b0828ac111b0ca60b");
    Check("share: no link without a Stats Key, without a member, or with a Site that is not a plain address",
        Share.LinkFor("members.example.org", "", Y, idA) == "" && Share.LinkFor("members.example.org", key, Y, Guid.Empty) == ""
        && Share.LinkFor("members.example.org/\"><script>", key, Y, idA) == "" && Share.LinkFor("not a site", key, Y, idA) == "");
    Check("share: a Site typed with https:// or a slash on the end still works",
        Share.LinkFor("https://members.example.org/", key, Y, idA) == Share.LinkFor("members.example.org", key, Y, idA) && Share.LinkFor("members.example.org", key, Y, idA).StartsWith(SitePage));

    // What is typed on the settings page wins over the data file; an empty box goes back to it.
    plugin.Configuration.Brand = "Typed Name";
    plugin.Configuration.Site = "members.example.org";
    var typed = await Options(r => AsUser(r, uidA!));
    Check("names: a name and site typed on the settings page win over the data file's",
        typed is not null && typed.Value.GetProperty("brand").GetString() == "Typed Name" && typed.Value.GetProperty("site").GetString() == "members.example.org");
    plugin.Configuration.Brand = "";

    // The companion site read the counts with the key a moment ago (above), so members now get their link.
    Check("share: the plugin noted that a companion site holds the key", plugin.Configuration.ShopLinked
        && Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Stats", r => AsAdmin(r))).Body).Contains("\"shop\":true"));
    var optA = await Options(r => AsUser(r, uidA!));
    string linkA = optA?.GetProperty("shareLink").GetString() ?? "";
    Check("share: a member now gets their own link, on the companion site and not on this server",
        linkA == SitePage + Share.Code(key, Y, idA) && linkA.Length == SitePage.Length + 40, linkA.Replace(key, "(key)"));
    Check("share: the link holds no name, no id and no key", !linkA.Contains(key) && !linkA.Contains(idA.ToString("N")) && !linkA.Contains("jellyfin", StringComparison.OrdinalIgnoreCase));
    var optB = await Options(r => AsUser(r, uidB!));
    Check("share: another member's link is different", optB is not null && optB.Value.GetProperty("shareLink").GetString() is { Length: > 40 } linkB && linkB != linkA);
    var optAdmin = await Options(r => { AsUser(r, uidA!); r.Headers.TryAddWithoutValidation("X-Test-Admin", "1"); });
    Check("share: an administrator is given no link", optAdmin is not null && optAdmin.Value.GetProperty("shareLink").GetString() == "");
    // How the link names its account: by Jellyfin id when the file has one, else by name.
    // Most accounts in the real file have no id, so the name form is the common one.
    string? who = null;
    var wrapped = app.Services.GetRequiredService<WrappedStore>();
    Check("share: the letters for a name match a companion site's too (fixed check value)",
        Share.Code(new string('k', 48), 2026, "n:made.up_name-1") == "0002eb58c8574619bebd2604f2386084273f897d");
    wrapped.For(idA, "Whatever Name", "B", "S", (_, w) => { who = w; return Array.Empty<KeyValuePair<string, string>>(); });
    Check("share: a member found by their id is named by that id", who == idA.ToString("N"));
    if (nameOnly is not null)
    {
        who = null;
        wrapped.For(Guid.NewGuid(), "  " + nameOnly.ToUpperInvariant() + " ", "B", "S", (_, w) => { who = w; return Array.Empty<KeyValuePair<string, string>>(); });
        Check("share: a member found by name is named by that name, as the file spells it", who == "n:" + nameOnly.Trim().ToLowerInvariant());
        try
        {
            var userType = typeof(IUserManager).GetMethod("GetUserById", new[] { typeof(Guid) })!.ReturnType;
            var fake = Activator.CreateInstance(userType, nameOnly.ToUpperInvariant(), "a", "b");
            ((UsersStub)(object)users).Lookup = _ => fake;
            var optN = await Options(r => AsUser(r, Guid.NewGuid().ToString("N")));
            ((UsersStub)(object)users).Lookup = null;
            string linkN = optN?.GetProperty("shareLink").GetString() ?? "";
            Check("share: a member with no id in the file gets a link too, made from their name",
                linkN == SitePage + Share.Code(key, Y, "n:" + nameOnly.Trim().ToLowerInvariant()) && !linkN[SitePage.Length..].Contains(nameOnly, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            ((UsersStub)(object)users).Lookup = null;
            Console.WriteLine("SKIP  a share link for a member matched by name (could not make a stand-in user: " + ex.GetType().Name + ")");
        }
    }

    // The community links follow the settings page.
    plugin.Configuration.Discord = "myCode1";
    plugin.Configuration.Telegram = "";
    plugin.Configuration.Forum = "javascript:alert(1)";
    var optC = await Options(r => AsUser(r, uidA!));
    Check("share: a code typed in the settings reaches the cards as a link; an empty box uses the data file's; a bad one hides that button",
        optC is not null && optC.Value.GetProperty("discord").GetString() == "https://discord.gg/myCode1"
        && optC.Value.GetProperty("telegram").GetString() == Share.Link("telegram", Host("telegram")) && optC.Value.GetProperty("forum").GetString() == "");
    plugin.Configuration.Discord = "";
    plugin.Configuration.Telegram = "";
    plugin.Configuration.Forum = "";
    plugin.Configuration.Site = "";

    // Where a share went.
    foreach (var json in new[]
    {
        "{\"e\":\"shared\",\"to\":\"discord\"}", "{\"e\":\"shared\",\"to\":\"discord\"}", "{\"e\":\"shared\",\"to\":\"link\"}",
        "{\"e\":\"shared\",\"to\":\"<script>\"}", "{\"e\":\"shared\",\"to\":5}", "{\"e\":\"save\",\"to\":\"discord\"}"
    })
    {
        await Send(HttpMethod.Post, "/KwickWrapped/Event", r => AsUser(r, uidA!), Ev(json));
    }

    var feed = await Send(HttpMethod.Get, "/KwickWrapped/StatsFeed", r => r.Headers.TryAddWithoutValidation("X-KwickWrapped-Key", key));
    bool toOk = false;
    string toText = "";
    if (feed.R.StatusCode == HttpStatusCode.OK)
    {
        using var d = JsonDocument.Parse(feed.Body);
        var w = d.RootElement.GetProperty("accounts")[0].GetProperty("web");
        toText = w.TryGetProperty("to", out var to) ? to.GetRawText() : "(none)";
        toOk = w.GetProperty("shares").GetInt32() == 6 && toText == "{\"discord\":2,\"link\":1}";
    }

    Check("share: the feed says where shares went (Discord twice, the link once); odd places are not kept", toOk, toText);
    var live = app.Services.GetRequiredService<StatsStore>();
    live.Flush();
    using (var after = new StatsStore(paths, NullLogger<StatsStore>.Instance))
    {
        Check("share: where they went is still there after a restart", after.Feed(Y).Contains("\"to\":{\"discord\":2,\"link\":1}"));
    }
}

// ---- the TV recap (1.1.0.0): file names, private ids and the upload door. The library itself
//      (and which video a member is played) needs a real Jellyfin and is not tested here.
{
    Check("tv: a video's file name is worked out the same way as the tool's (fixed check value)",
        TvStore.FileKey("  Made.Up_Name-1 ") == "31816c5a2a86ed0b2cdc6d9db6af5151");
    var hex = new string('a', 32);
    Check("tv: only the tool's own file names are taken",
        TvStore.GoodName(hex + ".mp4") && TvStore.GoodName("everyone.mp4") && TvStore.GoodName("poster.jpg") && TvStore.GoodName("backdrop.jpg")
        && !TvStore.GoodName("../" + hex + ".mp4") && !TvStore.GoodName("movie.mp4") && !TvStore.GoodName(new string('A', 32) + ".mp4")
        && !TvStore.GoodName(hex + ".mkv") && !TvStore.GoodName("everyone.mp4.exe") && !TvStore.GoodName("") && !TvStore.GoodName(null));

    var secret = new string('k', 48);
    Guid one = Guid.NewGuid(), two = Guid.NewGuid();
    var mine = TvIds.Personal(secret, Y, one);
    Check("tv: a member's private id leads back to that member and to nobody else",
        TvIds.Owner(secret, Y, mine) == one && mine != one && TvIds.Personal(secret, Y, one) == mine && TvIds.Personal(secret, Y, two) != mine);
    Check("tv: the private id is different every year and with every Stats Key",
        TvIds.Personal(secret, Y + 1, one) != mine && TvIds.Personal(new string('j', 48), Y, one) != mine && TvIds.Owner(new string('j', 48), Y, mine) != one);

    // The smallest file that is a real MP4: a header, a length (in seconds) and some padding.
    byte[] Mp4(uint seconds, int padding)
    {
        var o = new MemoryStream();
        void U32(uint v) => o.Write(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
        void Tag(string t) => o.Write(Encoding.ASCII.GetBytes(t));
        U32(20); Tag("ftyp"); Tag("isom"); U32(512); Tag("isom");
        U32(8 + 108); Tag("moov");
        U32(108); Tag("mvhd"); U32(0); U32(0); U32(0); U32(1000); U32(seconds * 1000); o.Write(new byte[80]);
        U32((uint)(8 + padding)); Tag("mdat"); o.Write(new byte[padding]);
        return o.ToArray();
    }

    var video = Mp4(60, 3000);
    var fileName = TvStore.FileKey(allNames[0]) + ".mp4";
    string Part(string name, long at, long size, int? year = null) => $"/KwickWrapped/Tv/Part?year={year ?? Y}&name={Uri.EscapeDataString(name)}&at={at}&size={size}";
    async Task<(HttpStatusCode Code, string Text)> Put(string path, byte[] bytes, Action<HttpRequestMessage>? who)
    {
        var res = await Send(HttpMethod.Post, path, who, new ByteArrayContent(bytes));
        return (res.R.StatusCode, Encoding.UTF8.GetString(res.Body));
    }

    Check("tv: the status needs an administrator",
        (await Send(HttpMethod.Get, "/KwickWrapped/Tv/Status")).R.StatusCode == HttpStatusCode.Unauthorized
        && (await Send(HttpMethod.Get, "/KwickWrapped/Tv/Status", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden);
    var tv0 = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Tv/Status", r => AsAdmin(r))).Body);
    Check("tv: switched off and empty to begin with", tv0.Contains("\"state\":\"off\"") && tv0.Contains("\"on\":false") && tv0.Contains($"\"accounts\":{total}") && tv0.Contains("\"with\":0") && tv0.Contains("\"everyone\":false"), tv0);

    Check("tv: an upload needs an administrator",
        (await Put(Part(fileName, 0, video.Length), video, null)).Code == HttpStatusCode.Unauthorized
        && (await Put(Part(fileName, 0, video.Length), video, r => AsUser(r, uidA!))).Code == HttpStatusCode.Forbidden);
    var refused = new List<HttpStatusCode>
    {
        (await Put(Part("../" + fileName, 0, video.Length), video, r => AsAdmin(r))).Code,
        (await Put(Part("movie.mp4", 0, video.Length), video, r => AsAdmin(r))).Code,
        (await Put(Part(fileName, 0, video.Length, Y - 1), video, r => AsAdmin(r))).Code,
        (await Put(Part(fileName, 0, 500), new byte[500], r => AsAdmin(r))).Code,
        (await Put(Part(fileName, 0, 100), video, r => AsAdmin(r))).Code,
        (await Put(Part("poster.jpg", 0, video.Length), video, r => AsAdmin(r))).Code
    };
    Check("tv: a wrong name, another year, a file that is not a video, too much data and a picture that is not one are all refused",
        refused.All(c => c == HttpStatusCode.BadRequest), string.Join(",", refused.Select(c => (int)c)));
    var tvDir = Path.Combine(work, "jf", "DataPath", "kwickwrapped", "tv", Y.ToString());
    Check("tv: nothing that was refused is kept", !Directory.Exists(tvDir) || !Directory.EnumerateFiles(tvDir, "*.mp4").Any() && !Directory.EnumerateFiles(tvDir, "*.jpg").Any());

    var half = video.Length / 2;
    var first1 = await Put(Part(fileName, 0, video.Length), video[..half], r => AsAdmin(r));
    var skip = await Put(Part(fileName, half + 10, video.Length), video[(half + 10)..], r => AsAdmin(r));
    var second = await Put(Part(fileName, half, video.Length), video[half..], r => AsAdmin(r));
    Check("tv: a video goes up in pieces; a piece out of step asks to start again and harms nothing",
        first1.Text.Contains("\"state\":\"more\"") && skip.Text.Contains("\"state\":\"restart\"") && second.Text.Contains("\"state\":\"done\""), $"{first1.Text} {skip.Text} {second.Text}");
    Check("tv: it landed whole in Jellyfin's data folder", File.Exists(Path.Combine(tvDir, fileName)) && File.ReadAllBytes(Path.Combine(tvDir, fileName)).AsSpan().SequenceEqual(video));
    var every = await Put(Part("everyone.mp4", 0, video.Length), video, r => AsAdmin(r));
    var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 0x4A, 0x46, 0x49, 0x46, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0xFF, 0xD9 };
    var pic = await Put(Part("poster.jpg", 0, jpeg.Length), jpeg, r => AsAdmin(r));
    var tv1 = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Tv/Status", r => AsAdmin(r))).Body);
    Check("tv: the status now counts one account's video, the one for everybody and the picture",
        every.Text.Contains("\"done\"") && pic.Text.Contains("\"done\"") && tv1.Contains("\"with\":1") && tv1.Contains("\"everyone\":true") && tv1.Contains("\"poster\":true")
        && tv1.Contains($"\"{fileName}\":{video.Length}") && tv1.Contains("\"state\":\"off\""), tv1);
    Check("tv: the status names no account", !allNames.Any(n => n.Length > 3 && tv1.Contains(n, StringComparison.OrdinalIgnoreCase)));
    Check("tv: the video's length is read from the file", TvStore.Mp4Ticks(Path.Combine(tvDir, fileName)) == 600_000_000L);
    var tvStore = app.Services.GetRequiredService<TvStore>();
    Check("tv: the store finds that account's video, the one for everybody, and nothing for a stranger",
        tvStore.VideoFor(Y, allNames[0]) == Path.Combine(tvDir, fileName) && tvStore.VideoFor(Y, "  " + allNames[0].ToUpperInvariant() + " ") == Path.Combine(tvDir, fileName)
        && tvStore.Everyone(Y) is not null && tvStore.VideoFor(Y, "no-such-account-zzz") is null && tvStore.VideoFor(Y + 1, allNames[0]) is null);
    Check("tv: removing the videos needs an administrator",
        (await Send(HttpMethod.Delete, "/KwickWrapped/Tv")).R.StatusCode == HttpStatusCode.Unauthorized
        && (await Send(HttpMethod.Delete, "/KwickWrapped/Tv", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden && File.Exists(Path.Combine(tvDir, fileName)));
    tvStore.Clear(Y);
    Check("tv: clearing the year removes its videos", !Directory.Exists(tvDir) || !Directory.EnumerateFiles(tvDir).Any());
}

// ================================================================= PART 4: the plugin counting on its own (1.2.0.0)
{
    // ---- rounding, the way the tool (Python) does it
    Check("count: numbers are rounded exactly as the tool rounds them",
        WrappedBuilder.Round(0.05, 1) == 0.1m && WrappedBuilder.Round(0.15, 1) == 0.1m && WrappedBuilder.Round(0.25, 1) == 0.2m
        && WrappedBuilder.Round(0.35, 1) == 0.3m && WrappedBuilder.Round(2.675, 2) == 2.67m && WrappedBuilder.Round(1.005, 2) == 1.0m
        && WrappedBuilder.Round(0.125, 2) == 0.12m && WrappedBuilder.Round(123456.789, 1) == 123456.8m && WrappedBuilder.Round(0, 1) == 0m);

    // ---- the kind of device
    string? K(string? app, string? device) => Devices.Kind(app, device);
    Check("count: the kind of device is told from the app and the device",
        K("Jellyfin Web", "Chrome") == "Web Browser" && K("Jellyfin Android TV", "AFTMM") == "Fire TV" && K("Jellyfin Android TV", "SHIELD Android TV") == "Android TV"
        && K("Jellyfin Roku", "Roku Ultra") == "Roku" && K("Jellyfin Mobile (iOS)", "iPhone") == "iPhone / iPad" && K("Jellyfin Android", "Pixel 8") == "Android Phone / Tablet"
        && K("Jellyfin Web", "Samsung Smart TV") == "Samsung TV" && K("Jellyfin Web", "LG Smart TV") == "LG TV" && K("Swiftfin tvOS", "Living Room") == "Apple TV"
        && K("Kodi", "Kodi (den)") == "Kodi" && K("Jellyfin Media Player", "DESKTOP-ABC") == "Computer",
        $"{K("Jellyfin Web", "Chrome")} {K("Jellyfin Android TV", "AFTMM")} {K("Jellyfin Web", "LG Smart TV")} {K("Kodi", "Kodi (den)")}");
    Check("count: an app the list does not know is shown by its own name, never the device's name",
        K("Some New App", "Sam's Tablet") == "Some New App" && K(null, null) is null && K("", " ") is null);

    // ---- adding up how long was watched
    {
        var t0 = new DateTime(2026, 7, 1, 20, 0, 0, DateTimeKind.Utc);
        long Tk(double seconds) => (long)(seconds * TimeSpan.TicksPerSecond);
        var c = new PlayClock(t0, 0, false);
        c.Heard(t0.AddSeconds(10), Tk(10), false);
        var a1 = c.Ms;                                                       // 10 s watched
        c.Heard(t0.AddSeconds(20), Tk(20), true);                            // paused at 20 s
        c.Heard(t0.AddMinutes(5), Tk(20), true);                             // still paused five minutes on
        c.Heard(t0.AddMinutes(5).AddSeconds(10), Tk(20), false);             // pressed play
        var a2 = c.Ms;                                                       // still 20 s
        c.Heard(t0.AddMinutes(5).AddSeconds(20), Tk(30), false);             // 10 s more
        c.Heard(t0.AddMinutes(5).AddSeconds(30), Tk(600), false);            // skipped ahead ten minutes in 10 s
        var a3 = c.Ms;                                                       // 40 s
        c.Heard(t0.AddHours(6), Tk(605), false);                             // the TV slept for hours; the video moved 5 s
        var a4 = c.Ms;                                                       // 45 s
        c.Heard(t0.AddHours(6).AddSeconds(10), Tk(300), false);              // rewound: the 10 s still went by
        Check("count: time paused, a skip ahead and a sleeping TV add nothing; a rewind still counts",
            a1 == 10_000 && a2 == 20_000 && a3 == 40_000 && a4 == 45_000 && c.Ms == 55_000, $"{a1} {a2} {a3} {a4} {c.Ms}");
        var quiet = new PlayClock(t0, 0, false);
        quiet.Heard(t0.AddMinutes(60), Tk(45 * 60), false);
        Check("count: an app that only says start and stop is counted by how far the video moved", quiet.Ms == 45 * 60_000, quiet.Ms.ToString());
    }

    // ---- the plays files
    {
        var pp = DispatchProxy.Create<IApplicationPaths, PathsStub>();
        ((PathsStub)(object)pp).Root = Path.Combine(work, "plays-only");
        var ps = new PlayStore(pp, NullLogger<PlayStore>.Instance);
        var since = ps.Since();
        Check("plays: the moment counting began is kept, not reset", new PlayStore(pp, NullLogger<PlayStore>.Instance).Since() == since && ps.Since() == since);
        var one = new Play
        {
            Start = new DateTime(2026, 3, 5, 1, 2, 3, 456, DateTimeKind.Utc), UserId = "0123456789abcdef0123456789abcdef", Name = "Someone", Kind = 'e',
            Title = "A Show: \"Quoted\" & Ünïcode", Episode = "Pilot", Year = 2020, Ms = 1_500_000, Runtime = 1_800_000, Season = 1, Number = 2,
            Client = "Jellyfin Web", Device = "Chrome", Img = "/Items/aa/Images/Primary", Id = "x1"
        };
        ps.Append(one);
        ps.Append(new Play { Start = new DateTime(2025, 12, 31, 23, 0, 0, DateTimeKind.Utc), UserId = one.UserId, Name = "Someone", Kind = 'm', Title = "New Year's Eve Movie", Ms = 900_000 });
        ps.Append(new Play { Start = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc), UserId = one.UserId, Name = "Someone", Kind = 'm', Title = "Last Summer", Ms = 900_000 });
        var back = ps.Read(2026);
        var same = back.FirstOrDefault(p => p.Id == "x1");
        Check("plays: a play comes back from the file exactly as it went in",
            same is not null && same.Start == one.Start && same.UserId == one.UserId && same.Name == one.Name && same.Kind == 'e' && same.Title == one.Title && same.Episode == "Pilot"
            && same.Year == 2020 && same.Ms == 1_500_000 && same.Runtime == 1_800_000 && same.Season == 1 && same.Number == 2 && same.Client == "Jellyfin Web"
            && same.Device == "Chrome" && same.Img == one.Img && same.DeviceKind is null);
        Check("plays: a year is read with the month either side of it, and nothing further away", back.Count == 2 && back.Any(p => p.Title == "New Year's Eve Movie") && ps.Counted(2026) == 1 && ps.Counted(2025) == 2);
        File.AppendAllText(Path.Combine(work, "plays-only", "DataPath", "kwickwrapped", "plays", "plays-2026-03.jsonl"), "this line is damaged\n\n");
        Check("plays: a damaged line is skipped, not fatal", ps.Read(2026).Count == 2);
        Check("plays: nothing has been brought in from the past at first", ps.Past(2026) is null && ps.ReadPast(2026).Count == 0);
        ps.SavePast(2026, "memory", "", new[] { one, one, one });
        ps.SavePast(2026, "reporting", "", new[] { one });
        Check("plays: plays brought in from the past are swapped as a whole, never added to", ps.ReadPast(2026).Count == 1 && ps.Past(2026) is { Source: "reporting", Plays: 1 });
    }

    // ---- working a year out, on a small made-up set
    {
        var ua = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var ub = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var plays = new List<Play>();
        var day = new DateTime(2026, 7, 1, 18, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 12; i++)
        {
            // twelve half-hour episodes for A: four a day over three days, in a browser
            plays.Add(new Play
            {
                Start = day.AddDays(i / 4).AddMinutes(31 * (i % 4)), UserId = ua, Name = "Old Name", Kind = 'e', Title = "Show One", Episode = "Episode " + (i + 1),
                Season = 1, Number = i + 1, Ms = 1_800_000, Runtime = 1_800_000, Client = "Jellyfin Web", Device = "Firefox", Img = "/Items/11/Images/Primary", Id = "a" + i
            });
        }

        plays.Add(new Play { Start = day.AddDays(5), UserId = ua, Name = "Old Name", Kind = 'm', Title = "A Movie", Year = 1999, Ms = 5_400_000, Runtime = 5_400_000, Client = "Jellyfin Roku", Device = "Roku", Img = "/Items/22/Images/Primary", Id = "am" });
        plays.Add(new Play { Start = day.AddDays(5), UserId = ua, Name = "Old Name", Kind = 'm', Title = "A Movie", Year = 1999, Ms = 5_400_000, Runtime = 5_400_000, Client = "Jellyfin Roku", Device = "Roku", Id = "am" });      // the same play twice
        plays.Add(new Play { Start = day.AddDays(6), UserId = ua, Name = "Old Name", Kind = 'm', Title = "Wrong Thing", Ms = 60_000, Runtime = 5_400_000, Id = "short" });                                                       // under two minutes
        plays.Add(new Play { Start = day.AddDays(6), UserId = ua, Name = "Old Name", Kind = 'm', Title = "Left Out", Ms = 3_600_000, Id = "skip" });                                                                           // an excluded title
        plays.Add(new Play { Start = day.AddDays(6), UserId = ua, Name = "Old Name", Kind = 'm', Title = "Your KwickWrapped 2026", Ms = 3_600_000, Id = "recap" });                                                             // the recap video itself
        plays.Add(new Play { Start = new DateTime(2025, 7, 1, 0, 0, 0, DateTimeKind.Utc), UserId = ua, Name = "Old Name", Kind = 'm', Title = "Last Year", Ms = 3_600_000, Id = "old" });
        plays.Add(new Play { Start = day.AddDays(7), UserId = ua, Name = "Old Name", Kind = 'm', Title = "Too Long", Ms = 99_000_000, Runtime = 6_000_000, Id = "long" });                                                    // longer than the movie itself
        plays.Add(new Play { Start = day, UserId = ub, Name = "Bee", Kind = 'e', Title = "Show One", Episode = "Episode 1", Season = 1, Number = 1, Ms = 1_200_000, Runtime = 1_800_000, Id = "b1" });

        var opts = new BuildOptions
        {
            Year = 2026, Server = "Bench", Zone = TimeZoneInfo.Utc, ExcludeTitles = new[] { " left out " }, Built = "2026-12-31T00:00:00",
            NameOf = id => id == ua ? "New Name" : null
        };
        var result = WrappedBuilder.Build(plays, opts);
        using var built = JsonDocument.Parse(result.Json);
        var bu = built.RootElement.GetProperty("users");
        Check("build: accounts are filed under the name they go by today, in small letters", bu.TryGetProperty("new name", out _) && bu.TryGetProperty("bee", out _) && result.Accounts == 2 && result.Full == 1);
        var A = bu.GetProperty("new name");
        var B = bu.GetProperty("bee");
        // 12 episodes x 30 min + a 90 min movie + a movie cut to 1.1 x its 100 minutes = 6 + 1.5 + 1.8333 hours
        Check("build: hours leave out the double, the too-short, the excluded, the recap video and last year; an over-long play is cut to the movie's length",
            A.GetProperty("hours").GetDecimal() == 9.3m && A.GetProperty("plays").GetInt32() == 14 && A.GetProperty("enough").GetBoolean() && result.Kept == 15,
            $"{A.GetProperty("hours").GetRawText()} hours, {A.GetProperty("plays").GetRawText()} plays, kept {result.Kept}");
        var show = A.GetProperty("top_shows")[0];
        Check("build: the top show, its episodes, its hours and its picture",
            show.GetProperty("title").GetString() == "Show One" && show.GetProperty("episodes").GetInt32() == 12 && show.GetProperty("hours").GetDecimal() == 6.0m
            && show.GetProperty("img").GetString() == "/Items/11/Images/Primary" && A.GetProperty("counts").GetProperty("movies").GetInt32() == 2);
        Check("build: the biggest day, the streak and the first thing watched",
            A.GetProperty("binge").GetProperty("date").GetString() == "2026-07-01" && A.GetProperty("binge").GetProperty("episodes").GetInt32() == 4
            && A.GetProperty("streak").GetProperty("days").GetInt32() == 3 && A.GetProperty("first").GetProperty("title").GetString() == "Show One"
            && A.GetProperty("days_active").GetInt32() == 5 && A.GetProperty("top_month").GetInt32() == 7, A.GetProperty("binge").GetRawText() + A.GetProperty("streak").GetRawText());
        var dev = A.GetProperty("devices");
        Check("build: where they watch is the kind of device and a share, never a device's name",
            dev.GetArrayLength() == 2 && dev[0].GetProperty("name").GetString() == "Web Browser" && dev[0].GetProperty("pct").GetInt32() == 80 && dev[1].GetProperty("name").GetString() == "Roku"
            && !result.Json.Contains("Firefox"), dev.GetRawText());
        Check("build: every account carries its Jellyfin id, so a rename never loses it", A.GetProperty("uid").GetString() == ua && B.GetProperty("uid").GetString() == ub);
        Check("build: an account with little watched gets the short card and nothing more",
            !B.GetProperty("enough").GetBoolean() && B.GetProperty("hours").GetDecimal() == 0.3m && B.EnumerateObject().Select(p => p.Name).OrderBy(n => n).SequenceEqual(new[] { "enough", "hours", "plays", "server", "uid", "v", "year" }));
        Check("build: the file holds no member count anywhere", !result.Json.Contains("\"of\"") && !result.Json.Contains("\"members\"") && !result.Json.Contains("\"fans\"") && A.TryGetProperty("rank", out var rk) && rk.GetInt32() == 1 && !A.TryGetProperty("top_pct", out _));
        bool Refused(string json)
        {
            try { WrappedBuilder.NoCounts(json); return false; }
            catch (InvalidDataException) { return true; }
        }

        Check("build: a file that would give a member count away is refused",
            Refused("{\"community\":{\"members\":5},\"users\":{}}") && Refused("{\"community\":{},\"users\":{\"a\":{\"top_shows\":[{\"fans\":3}]}}}")
            && Refused("{\"community\":{},\"users\":{\"a\":{\"rank\":3,\"top_pct\":9}}}") && Refused("{\"community\":{},\"users\":{\"a\":{\"rank\":11}}}") && !Refused(result.Json));

        // the year is counted in the chosen time zone: 3 AM UTC on January 1 is still last year in Chicago
        var edge = Enumerable.Range(0, 12).Select(i => new Play { Start = new DateTime(2026, 1, 1, 3, 0, 0, DateTimeKind.Utc).AddMinutes(i), UserId = ua, Name = "N", Kind = 'm', Title = "Midnight " + i, Ms = 1_800_000 }).ToList();
        var inUtc = WrappedBuilder.Build(edge, new BuildOptions { Year = 2026, Zone = TimeZoneInfo.Utc });
        var inChicago = WrappedBuilder.Build(edge, new BuildOptions { Year = 2026, Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago") });
        Check("build: the year turns over at midnight in the chosen time zone", inUtc.Kept == 12 && inChicago.Kept == 0);
    }

    // ---- the months before the plugin was installed
    {
        var u = "cccccccccccccccccccccccccccccccc";
        var t = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var marks = new List<Play>();
        for (var i = 0; i < 60; i++)
        {
            // a whole show ticked off as "played" within one minute
            marks.Add(new Play { Start = t.AddSeconds(i), UserId = u, Name = "N", Kind = 'e', Title = "Ticked Off", Number = i, Ms = 2_400_000, Runtime = 2_400_000 });
        }

        marks.Add(new Play { Start = t.AddDays(1), UserId = u, Name = "N", Kind = 'e', Title = "Really Watched", Number = 1, Ms = 2_400_000, Runtime = 2_400_000 });
        marks.Add(new Play { Start = t.AddDays(1).AddMinutes(41), UserId = u, Name = "N", Kind = 'e', Title = "Really Watched", Number = 2, Ms = 2_400_000, Runtime = 2_400_000 });
        var from = PastPlays.FromMarks(marks);
        Check("past: a season ticked off in one go counts as one episode, and real viewing is left alone",
            from.Where(p => p.Title == "Ticked Off").Sum(p => p.Ms) == 59_000 + 2_400_000 && from.Where(p => p.Title == "Really Watched").Sum(p => p.Ms) == 4_800_000,
            from.Where(p => p.Title == "Ticked Off").Sum(p => p.Ms).ToString());

        // a row of the Playback Reporting plugin's record, for something no longer in the library
        Play? Row(string type, string name, long seconds = 1500, string when = "2026-03-04 21:15:07.1234567") =>
            PastPlays.FromReportingRow(when, u, "dddddddddddddddddddddddddddddddd", type, name, "Jellyfin Roku", "Roku Ultra", seconds, _ => null, _ => "Sam");
        var ep = Row("Episode", "Some Show - s02e07 - The One - With A Dash");
        var mv = Row("Movie", "Some Movie");
        var au = Row("Audio", "An Artist - A Song (An Album)");
        var local = DateTime.SpecifyKind(new DateTime(2026, 3, 4, 21, 15, 7).AddTicks(1234567), DateTimeKind.Local).ToUniversalTime();
        Check("past: an episode in the Playback Reporting record is read (show, season, episode, length, when)",
            ep is { Kind: 'e', Title: "Some Show", Season: 2, Number: 7, Ms: 1_500_000, Name: "Sam", Client: "Jellyfin Roku" } && ep.Episode == "The One - With A Dash" && ep.Start == local && ep.UserId == u,
            ep is null ? "null" : $"{ep.Title} s{ep.Season}e{ep.Number} {ep.Start:o}");
        Check("past: a movie and a track in that record are read", mv is { Kind: 'm', Title: "Some Movie" } && au is { Kind: 't', Title: "An Artist" });
        Check("past: rows that are no play at all are left out", Row("Episode", "X", 0) is null && Row("Photo", "A Picture") is null && Row("Movie", "X", 60, "not a date") is null && Row("Movie", " ") is null);
        Check("past: the same row read twice is the same play (so it is counted once)", Row("Movie", "Some Movie")!.Id == mv!.Id && Row("Movie", "Some Movie", 1500, "2026-03-05 10:00:00")!.Id != mv.Id);
        Check("past: a time stamp in that record is the server's local time, unless it says otherwise",
            PastPlays.Stamp("2026-03-04 21:15:07.1234567") == local && PastPlays.Stamp("2026-03-04T21:15:07Z") == new DateTime(2026, 3, 4, 21, 15, 7, DateTimeKind.Utc)
            && PastPlays.Stamp("nonsense") is null && PastPlays.Stamp(null) is null && PastPlays.Stamp(" ") is null);

        // the record and Jellyfin's memory joined (1.2.1.0): that plugin keeps three months out of
        // the box, so its record usually starts part-way through the year
        Play Rec(int month, int day) => new Play { Start = new DateTime(2026, month, day, 20, 0, 0, DateTimeKind.Utc), UserId = u, Name = "N", Kind = 'm', Title = "In The Record", Ms = 3_600_000, Runtime = 3_600_000, Client = "Jellyfin Roku", Device = "Roku Ultra", Id = "pr:" + month + "-" + day };
        Play Mem(int month, int day) => new Play { Start = new DateTime(2026, month, day, 20, 0, 0, DateTimeKind.Utc), UserId = u, Name = "N", Kind = 'm', Title = "Remembered", Ms = 3_600_000, Runtime = 3_600_000, Id = "mem:" + month + "-" + day };
        var record = new List<Play> { Rec(9, 14), Rec(10, 2), Rec(11, 20) };
        var memory = new List<Play> { Mem(2, 3), Mem(5, 9), Mem(9, 20), Mem(12, 1) };       // the last two are from after the record starts
        var sept = new DateTime(2026, 9, 12, 5, 0, 0, DateTimeKind.Utc);
        DateTime? asked = null;
        List<Play> Before(DateTime edge)
        {
            asked = edge;
            return memory.Where(p => p.Start < edge).ToList();
        }

        var both = PastPlays.Join(new List<Play>(record), sept, 2026, Before);
        var kept = PastPlays.ReadBothNote(both.Note);
        Check("past: a record that starts in September is joined with Jellyfin's memory of the months before it",
            both.Source == "both" && both.Plays.Count == 5 && asked == sept && both.Plays.Count(p => (p.Id ?? "").StartsWith("pr:")) == 3
            && both.Plays.Where(p => (p.Id ?? "").StartsWith("mem:")).All(p => p.Start < sept) && both.Plays.Select(p => p.Id).Distinct().Count() == 5,
            $"{both.Source} {both.Plays.Count}");
        Check("past: a joined past keeps where the record starts and how much came from before it",
            kept.Older == 2 && DateTime.Parse(kept.Starts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) == sept, both.Note);
        var joinedYear = WrappedBuilder.Build(both.Plays, new BuildOptions { Year = 2026, Zone = TimeZoneInfo.Utc, MinHours = 0, MinPlays = 0 });
        Check("past: the joined plays add up as one year (five hours, five plays)", joinedYear.Kept == 5 && joinedYear.Json.Contains("\"hours\":5") && joinedYear.Json.Contains("\"plays\":5"), joinedYear.Kept.ToString());

        asked = null;
        var lastYear = PastPlays.Join(new List<Play>(record), new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc), 2026, Before);
        var newYear = PastPlays.Join(new List<Play>(record), new DateTime(2026, 1, 1, 6, 0, 0, DateTimeKind.Utc), 2026, Before);
        var unknown = PastPlays.Join(new List<Play>(record), null, 2026, Before);
        Check("past: a record that reaches back to the new year is used on its own, and Jellyfin's memory is not asked",
            lastYear is { Source: "reporting", Note: "" } && lastYear.Plays.Count == 3 && newYear.Source == "reporting" && unknown.Source == "reporting" && asked is null);
        var nothing = PastPlays.Join(new List<Play>(record), sept, 2026, _ => new List<Play>());
        var broken = PastPlays.Join(new List<Play>(record), sept, 2026, _ => throw new InvalidOperationException("no"));
        Check("past: with nothing remembered from before, or Jellyfin's memory unreadable, the record's plays are kept as they are",
            nothing is { Source: "reporting", Note: "" } && nothing.Plays.Count == 3 && broken is { Source: "reporting", Note: "" } && broken.Plays.Count == 3);
        // the record's first row is written some seconds after its play began, so Jellyfin's memory dates
        // that same play just before the record starts: it must not be counted from both
        var thing = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
        var firstRow = PastPlays.FromReportingRow("2026-09-12 05:00:20", u, thing, "Movie", "First In The Record", "Jellyfin Roku", "Roku Ultra", 5400, _ => null, _ => "N")!;
        var recordStarts = PastPlays.Stamp("2026-09-12 05:00:20")!.Value;
        var sameInMemory = new Play { Start = recordStarts.AddSeconds(-20), UserId = u, Name = "N", Kind = 'm', Title = "First In The Record", Ms = 7_200_000, Runtime = 7_200_000, Id = "mem:" + u + "|" + thing.ToUpperInvariant() };
        var otherMember = new Play { Start = recordStarts.AddSeconds(-20), UserId = "ffffffffffffffffffffffffffffffff", Name = "O", Kind = 'm', Title = "First In The Record", Ms = 7_200_000, Runtime = 7_200_000, Id = "mem:ffffffffffffffffffffffffffffffff|" + thing };
        var edgeCase = PastPlays.Join(new List<Play> { firstRow }, recordStarts, 2026, _ => new List<Play> { Mem(2, 3), sameInMemory, otherMember });
        Check("past: the play the record opens with is not counted again from Jellyfin's memory",
            edgeCase.Source == "both" && edgeCase.Plays.Count == 3 && edgeCase.Plays.Count(p => p.UserId == u && p.Title == "First In The Record") == 1
            && edgeCase.Plays.Any(p => p.UserId != u) && PastPlays.ReadBothNote(edgeCase.Note).Older == 2, $"{edgeCase.Source} {edgeCase.Plays.Count}");
        var onlyTheSame = PastPlays.Join(new List<Play> { firstRow }, recordStarts, 2026, _ => new List<Play> { sameInMemory });
        Check("past: when that is all Jellyfin remembers from before, the record stands on its own", onlyTheSame is { Source: "reporting", Note: "" } && onlyTheSame.Plays.Count == 1);
        Check("past: a note that is not a joined one reads as nothing",
            PastPlays.ReadBothNote("") == (string.Empty, 0) && PastPlays.ReadBothNote(null) == (string.Empty, 0)
            && PastPlays.ReadBothNote("This plugin was already counting when the year began.") == (string.Empty, 0) && PastPlays.ReadBothNote("|3") == (string.Empty, 0));
    }

    // ---- which file members are shown: an uploaded one, or the plugin's own
    {
        var p4 = DispatchProxy.Create<IApplicationPaths, PathsStub>();
        ((PathsStub)(object)p4).Root = Path.Combine(work, "two-files");
        var mode = "auto";
        var st = new WrappedStore(p4, NullLogger<WrappedStore>.Instance) { Mode = () => mode };
        var mine = "{\"v\":1,\"year\":2031,\"server\":\"Counted Here\",\"users\":{\"zed\":{\"v\":1,\"enough\":false,\"hours\":1.0,\"plays\":2}}}";
        Check("source: with nothing uploaded, the plugin's own count is what would be shown", st.Source() == "count" && st.Status().Contains("\"loaded\":false") && st.Whole() is null);
        Check("source: what the plugin works out is checked like any data file", st.SaveBuilt("{\"v\":1,\"year\":2031,\"users\":{}}") is not null && st.SaveBuilt(mine) is null);
        Check("source: the plugin's own count is now what members get", st.Year() == 2031 && st.For(Guid.Empty, "ZED", "B", "S") is not null && st.Status().Contains("\"source\":\"count\"") && st.Whole() == mine);
        Check("source: an uploaded file takes over (auto)", (await st.SaveAsync(new MemoryStream(raw), CancellationToken.None)) is null && st.Source() == "upload" && st.Year() == Y && st.For(Guid.Empty, "zed", "B", "S") is null);
        mode = "count";
        Check("source: set to the plugin's own count, the uploaded file is kept but not shown", st.Source() == "count" && st.Year() == 2031 && st.Status().Contains("\"hasUpload\":true") && st.Status().Contains("\"hasBuilt\":true"));
        Check("source: the status says when the uploaded file arrived", st.Status().Contains("\"uploadedAt\":\"20"));
        mode = "upload";
        Check("source: set to the uploaded file, that is what is shown", st.Source() == "upload" && st.Year() == Y);
        mode = "auto";
        Check("source: removing the uploaded file hands back to the plugin's own count, which is untouched",
            st.RemoveUploaded() && st.Source() == "count" && st.Year() == 2031 && st.Whole() == mine && st.Status().Contains("\"hasUpload\":false") && !st.RemoveUploaded());
    }

    Check("count: removing the uploaded file is for administrators only",
        (await Send(HttpMethod.Delete, "/KwickWrapped/Data")).R.StatusCode == HttpStatusCode.Unauthorized
        && (await Send(HttpMethod.Delete, "/KwickWrapped/Data", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
        && Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Status", r => AsAdmin(r))).Body).Contains("\"hasUpload\":true"));

    // ---- through the web addresses, on the running plugin
    {
        Check("count: where counting stands is for administrators only",
            (await Send(HttpMethod.Get, "/KwickWrapped/Count/Status")).R.StatusCode == HttpStatusCode.Unauthorized
            && (await Send(HttpMethod.Get, "/KwickWrapped/Count/Status", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Post, "/KwickWrapped/Count/Build?year=" + Y, r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Get, "/KwickWrapped/Data", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
            && (await Send(HttpMethod.Get, "/KwickWrapped/Data")).R.StatusCode == HttpStatusCode.Unauthorized);
        var cs = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Count/Status", r => AsAdmin(r))).Body);
        // The status page counts "this season's" year; the data file here may be for another one.
        var thisSeason = Y == (DateTime.Now.Month == 1 ? DateTime.Now.Year - 1 : DateTime.Now.Year);
        Check("count: the plugin is counting from the start, with nothing worked out yet", cs.Contains("\"counting\":true") && cs.Contains("\"running\":false") && cs.Contains("\"counted\":0"), cs);
        Check("count: a silly year is refused", (await Send(HttpMethod.Post, "/KwickWrapped/Count/Build?year=1999", r => AsAdmin(r))).R.StatusCode == HttpStatusCode.BadRequest);

        // a member watches twelve things; the plugin writes them down (here the bench writes them, as the recorder would)
        var watcher = Guid.NewGuid();
        var wid = watcher.ToString("N");
        var appPlays = app.Services.GetRequiredService<PlayStore>();
        for (var i = 0; i < 12; i++)
        {
            appPlays.Append(new Play
            {
                Start = new DateTime(Y, 7, 1 + i, 19, 0, 0, DateTimeKind.Utc), UserId = wid, Name = "Bench Watcher", Kind = 'm', Title = "Bench Movie " + i, Year = 2000 + i,
                Ms = 3_600_000, Runtime = 3_600_000, Client = "Jellyfin Web", Device = "Chrome", Img = "/Items/" + i.ToString("x32") + "/Images/Primary"
            });
        }

        var userType = typeof(IUserManager).GetMethod("GetUserById", new[] { typeof(Guid) })!.ReturnType;
        var fakeWatcher = Activator.CreateInstance(userType, "Bench Watcher", "a", "b");
        ((UsersStub)(object)users).Lookup = id => id == watcher ? fakeWatcher : null;

        var go = await Send(HttpMethod.Post, "/KwickWrapped/Count/Build?year=" + Y, r => AsAdmin(r));
        var state = "";
        for (var i = 0; i < 100; i++)
        {
            await Task.Delay(100);
            state = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Count/Status", r => AsAdmin(r))).Body);
            if (state.Contains("\"running\":false")) { break; }
        }

        Check("count: an administrator can have the year worked out, and it finishes without a problem",
            go.R.StatusCode == HttpStatusCode.OK && state.Contains("\"running\":false") && state.Contains("\"problem\":\"\"")
            && (!thisSeason || (state.Contains("\"counted\":12") && state.Contains("\"pastSource\":\"memory\""))), state);
        var st2 = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Status", r => AsAdmin(r))).Body);
        Check("count: an uploaded file is still what members see until the setting says otherwise", st2.Contains("\"source\":\"upload\"") && st2.Contains("\"hasBuilt\":true") && st2.Contains($"\"accounts\":{total}"), st2);

        plugin.Configuration.Source = "count";
        var st3 = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Status", r => AsAdmin(r))).Body);
        var mineNow = await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, wid));
        var mineText = Encoding.UTF8.GetString(mineNow.Body);
        Check("count: switched to the plugin's own count, a member gets the year worked out here",
            st3.Contains("\"source\":\"count\"") && st3.Contains("\"accounts\":1") && mineNow.R.StatusCode == HttpStatusCode.OK && mineText.Contains("\"plays\":12") && mineText.Contains("\"enough\":true")
            && mineText.Contains("Bench Movie") && mineText.Contains("\"Web Browser\""), st3 + " / status " + (int)mineNow.R.StatusCode);
        Check("count: a member the count has nothing for gets nothing", (await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.NotFound);
        var whole = await Send(HttpMethod.Get, "/KwickWrapped/Data", r => AsAdmin(r));
        Check("count: an administrator can download the data file in use", whole.R.StatusCode == HttpStatusCode.OK && Encoding.UTF8.GetString(whole.Body).Contains("\"bench watcher\"")
            && (whole.R.Content.Headers.ContentDisposition?.FileName ?? "").Contains($"kwickwrapped-{Y}-jellyfin.json"));
        plugin.Configuration.Source = "auto";
        ((UsersStub)(object)users).Lookup = null;
        var backTo = await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, uidA!));
        Check("count: switched back, members get the uploaded file again", backTo.R.StatusCode == HttpStatusCode.OK && JsonDocument.Parse(backTo.Body).RootElement.GetProperty("me").GetRawText() == blockA);

        // a past joined from the Playback Reporting record and Jellyfin's memory (1.2.1.0), as the settings page is told of it
        Check("count: a past from one place has no joined part to report", !thisSeason || (state.Contains("\"pastOlder\":0") && state.Contains("\"pastRecordFrom\":\"\"")), state);
        // On a month's first or last day another time zone may already be in the other month, so
        // only the field's presence is asked for then.
        var monthEdge = DateTime.Now.Day == 1 || DateTime.Now.AddDays(1).Day == 1;
        Check("count: the settings page is told whether a Wrapped is due now",
            state.Contains("\"inSeason\":" + (BuildService.InSeason(DateTime.Now) ? "true" : "false")) || (monthEdge && state.Contains("\"inSeason\":")), state);
        var recordFrom = new DateTime(Y, 9, 12, 5, 0, 0, DateTimeKind.Utc);
        var joinedPlay = new Play { Start = new DateTime(Y, 3, 1, 19, 0, 0, DateTimeKind.Utc), UserId = wid, Name = "Bench Watcher", Kind = 'm', Title = "Bench Movie Before", Ms = 3_600_000, Runtime = 3_600_000 };
        appPlays.SavePast(Y, "both", PastPlays.BothNote(recordFrom, 2), new[] { joinedPlay, joinedPlay, joinedPlay, joinedPlay, joinedPlay });
        var joinedState = Encoding.UTF8.GetString((await Send(HttpMethod.Get, "/KwickWrapped/Count/Status", r => AsAdmin(r))).Body);
        Check("count: the settings page is told where the record starts and how many plays came from before it",
            !thisSeason || (joinedState.Contains("\"pastSource\":\"both\"") && joinedState.Contains("\"pastPlays\":5") && joinedState.Contains("\"pastOlder\":2")
                && joinedState.Contains("\"pastRecordFrom\":\"" + recordFrom.ToString("o", CultureInfo.InvariantCulture) + "\"")), joinedState);
    }

    // ---- the same plays through the tool and through the plugin must give the same file
    if (sameDir is not null && File.Exists(Path.Combine(sameDir, "plays.jsonl")))
    {
        using var about = JsonDocument.Parse(File.ReadAllText(Path.Combine(sameDir, "case.json")));
        var c = about.RootElement;
        var fed = File.ReadLines(Path.Combine(sameDir, "plays.jsonl")).Select(Play.FromLine).Where(p => p is not null).Select(p => p!).ToList();
        var hostBlock = new Dictionary<string, string>();
        foreach (var p in c.GetProperty("host").EnumerateObject()) { hostBlock[p.Name] = p.Value.GetString() ?? ""; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var got = WrappedBuilder.Build(fed, new BuildOptions
        {
            Year = c.GetProperty("year").GetInt32(), Server = c.GetProperty("server").GetString()!, Zone = TimeZoneInfo.FindSystemTimeZoneById(c.GetProperty("zone").GetString()!),
            MinPlaySeconds = c.GetProperty("min_play_seconds").GetInt32(), MinHours = c.GetProperty("min_hours").GetInt32(), MinPlays = c.GetProperty("min_plays").GetInt32(),
            TopShows = c.GetProperty("top_shows").GetInt32(), TopMovies = c.GetProperty("top_movies").GetInt32(), FanMinutes = c.GetProperty("fan_minutes").GetInt32(),
            ExcludeTitles = c.GetProperty("exclude_titles").EnumerateArray().Select(x => x.GetString() ?? "").ToArray(), Built = c.GetProperty("built").GetString(), Host = hostBlock
        });
        clock.Stop();
        using var mineDoc = JsonDocument.Parse(got.Json);
        using var toolDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(sameDir, "expected.json")));
        var mineUsers = mineDoc.RootElement.GetProperty("users");
        var toolUsers = toolDoc.RootElement.GetProperty("users");
        int accounts = 0, identical = 0, n = 0;
        var notes = new List<string>();
        foreach (var u in toolUsers.EnumerateObject())
        {
            accounts++;
            n++;
            var d = mineUsers.TryGetProperty(u.Name, out var m) ? Diff(u.Value, m, "") : "the plugin has no such account";
            if (d is null) { identical++; }
            else if (notes.Count < 6) { notes.Add($"account #{n}: {d}"); }
        }

        var extra = mineUsers.EnumerateObject().Count() - accounts;
        Console.WriteLine($"same-answer check: {fed.Count} plays, {accounts} accounts, worked out by the plugin in {clock.ElapsedMilliseconds} ms");
        Check($"same answer: every account ({accounts}) is identical to what the tool works out from the same plays", identical == accounts && extra == 0 && accounts > 0,
            $"{identical} of {accounts} identical, {extra} extra; " + string.Join(" | ", notes));
        foreach (var part in new[] { "community", "settings", "through", "year", "server", "built", "v" })
        {
            var d = Diff(toolDoc.RootElement.GetProperty(part), mineDoc.RootElement.GetProperty(part), part);
            if (part == "community" || d is not null) { Check($"same answer: the \"{part}\" part is identical", d is null, d ?? ""); }
        }
    }
    else
    {
        Console.WriteLine("same-answer check: not run (no plays were handed over)");
    }
}

// ---- the TV videos made on this server (1.3.0.0): the QR code, the sound, the slides, a whole
// run with a real ffmpeg, and deleting a year. This part ends by deleting the year, so it is last.
{
    // The QR code. The same addresses through the Python "qrcode" library (bytes, medium error
    // correction, one piece) gave squares with these fingerprints; "none" = too long for a code.
    string Finger(bool[,]? g)
    {
        if (g is null) { return "none"; }
        var n = g.GetLength(0);
        var rows = Enumerable.Range(0, n).Select(r => string.Concat(Enumerable.Range(0, n).Select(c => g[r, c] ? '1' : '0')));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", rows)))).ToLowerInvariant()[..16];
    }

    const string QrBase = "https://media.example-server.tv/kwickwrapped/web/?from=tv&code=";
    string Filled(int n)
    {
        var filler = string.Concat(Enumerable.Range(0, n).Select(i => "abcdefghijklmnopqrstuvwxyz"[(i * 7) % 26]));
        return n < QrBase.Length ? (QrBase + filler)[..n] : QrBase + filler[..(n - QrBase.Length)];
    }

    var codes = new (string Text, string Want)[]
    {
        ("a", "e8ab680854e4019c"), ("https://ex.tv/w", "1096c729eb1237b3"), ("https://jellyfin.example.tv/KwickWrapped/Web/", "d3cbb9e3884f8c37"),
        ("https://example.shop/wrapped.php", "8fb786d4556c35a6"), ("http://192.168.1.20:8096/KwickWrapped/Web/", "1c4419edf729f4b1"),
        (Filled(10), "71d8c9a10fa4878e"), (Filled(30), "8671ed76780530c0"), (Filled(50), "d7f434eb4a4d828e"), (Filled(75), "7ce325d43577d753"),
        (Filled(100), "bb0b22267297b59f"), (Filled(110), "4ae879faad1d227b"), (Filled(120), "99363a84ca43f8e2"), (Filled(125), "ce5c2ee7c451212f"),
        (Filled(150), "7325bd2aace1f198"), (Filled(175), "14f4655d25e1419f"), (Filled(200), "77fd026327da14ef"), (Filled(213), "8cc7bdfeecf0582d"),
        (Filled(214), "none"), ("café 映画", "2c2b738e0e2fd6c4")
    };
    var wrongCodes = codes.Count(c => Finger(Qr.Make(c.Text)) != c.Want);
    var codeSizes = codes.Select(c => Qr.Make(c.Text)).Where(g => g is not null).Select(g => (g!.GetLength(0) - 17) / 4).Distinct().Count();
    Check("videos: the QR code has the same squares as the Python qrcode library, for every size of code", wrongCodes == 0 && codeSizes == 10, $"{wrongCodes} different, {codeSizes} sizes");
    Check("videos: no address, or one too long for a code, gives no QR code (the slide shows the logo instead)", Qr.Make("") is null && Qr.Make(null) is null && Qr.Make(Filled(400)) is null);

    // The sound.
    var bed = Path.Combine(work, "bed.wav");
    Music.Write(bed, 12.5);
    var wav = File.ReadAllBytes(bed);
    var frames = (int)(12.5 * 48000);
    int peak = 0;
    for (var i = 44; i + 1 < wav.Length; i += 2) { peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(wav, i))); }
    Check("videos: the sound is a 48 kHz stereo WAV of the length asked for, quiet, fading in and out",
        wav.Length == 44 + (frames * 4) && Encoding.ASCII.GetString(wav, 0, 4) == "RIFF" && BitConverter.ToInt32(wav, 24) == 48000 && BitConverter.ToInt16(wav, 22) == 2
        && peak > 6000 && peak <= 9831 && Math.Abs((int)BitConverter.ToInt16(wav, 44)) < 20 && Math.Abs((int)BitConverter.ToInt16(wav, wav.Length - 4)) < 20,
        $"{wav.Length} bytes, loudest {peak}");

    // The slides, drawn the way a Jellyfin server draws them (SkiaSharp), into pictures.
    using var whole = JsonDocument.Parse(raw);
    var community = whole.RootElement.TryGetProperty("community", out var com) && com.ValueKind == JsonValueKind.Object ? com : (JsonElement?)null;
    var through = whole.RootElement.TryGetProperty("through", out var thr) ? thr.GetString() ?? "" : "";
    bool Png1080(string file)
    {
        var b = File.ReadAllBytes(file);
        return b.Length > 2000 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G' && ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19]) == 1920 && ((b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]) == 1080;
    }

    try
    {
        using var fonts = new Fonts();
        using var meDoc = JsonDocument.Parse(blockA!);
        var mineCtx = new SlideContext { Year = Y, Me = meDoc.RootElement, Community = community, Through = through, Brand = "Example TV", Site = "example.tv", Page = "https://jellyfin.example.tv/KwickWrapped/Web/", Shift = -6 };
        var mineClips = Renderer.Draw(mineCtx, fonts, Path.Combine(work, "slides-me"), out var mineSlides);
        var allCtx = new SlideContext { Year = Y, Me = null, Community = community, Through = through, Brand = "Example TV", Site = "", Page = "", Shift = 0 };
        var allClips = Renderer.Draw(allCtx, fonts, Path.Combine(work, "slides-all"), out var allSlides);
        Check("videos: a member's slides are drawn as 1920x1080 pictures, opening on the banner and ending on Share",
            mineClips.Count >= 4 && mineClips[0].Id == "banner" && mineSlides[0].Id == "intro" && mineSlides[^1].Id == "share" && mineClips.All(c => Png1080(c.Png)),
            $"{mineClips.Count} pictures: {string.Join(",", mineSlides.Select(s => s.Id))}");
        Check("videos: the video for everyone else is drawn too, with no member's numbers in it",
            allClips.Count >= 4 && allSlides[0].Id == "intro" && allSlides[^1].Id == "share" && allClips.All(c => Png1080(c.Png))
            && !allSlides.Any(s => s.Id is "hours" or "show1" or "binge" or "streak" or "rank" or "devices"),
            string.Join(",", allSlides.Select(s => s.Id)));
        Check("videos: the last slide carries the QR code only when there is an address for it", Slides.HasCode(mineCtx) && !Slides.HasCode(allCtx));
        Check("videos: pictures change the way the tool's do (banner fades in, slides push left, a slide's second half fades)",
            mineClips[0].Change is null && mineClips[1].Change == "fade" && mineClips.Skip(2).All(c => c.Change is "fade" or "smoothleft") && mineClips.Any(c => c.Change == "smoothleft"));
    }
    catch (Exception ex)
    {
        Check("videos: the slides can be drawn on this computer", false, ex.GetType().Name + ": " + ex.Message);
    }

    // Asking for videos while there is no ffmpeg says so in plain words and makes nothing.
    async Task<JsonElement> Tv() => JsonDocument.Parse((await Send(HttpMethod.Get, "/KwickWrapped/Tv/Status", r => AsAdmin(r))).Body).RootElement.Clone();
    async Task<JsonElement> Made(int seconds)
    {
        var t = await Tv();
        for (var i = 0; i < seconds * 4 && t.GetProperty("making").GetProperty("running").GetBoolean(); i++)
        {
            await Task.Delay(250);
            t = await Tv();
        }

        return t;
    }

    Plugin.Instance!.Configuration.Source = "auto";
    var back = await Send(HttpMethod.Post, "/KwickWrapped/Data", r => AsAdmin(r), new ByteArrayContent(raw));
    await Send(HttpMethod.Delete, "/KwickWrapped/Tv", r => AsAdmin(r));
    Check("videos: making and storage are for administrators only",
        (await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make")).R.StatusCode == HttpStatusCode.Unauthorized
        && (await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
        && (await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make/Stop", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
        && (await Send(HttpMethod.Get, "/KwickWrapped/Storage")).R.StatusCode == HttpStatusCode.Unauthorized
        && (await Send(HttpMethod.Get, "/KwickWrapped/Storage", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
        && (await Send(HttpMethod.Delete, $"/KwickWrapped/Storage/{Y}?what=all", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.Forbidden
        && back.R.StatusCode == HttpStatusCode.OK);
    Check("videos: deleting this year's videos is remembered, so they are not made again by themselves", Plugin.Instance.Configuration.TvSkipYear == Y);
    ((EncoderStub)(object)encoder).Path = "";
    await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make", r => AsAdmin(r));
    var none = (await Made(20)).GetProperty("making");
    Check("videos: with no ffmpeg on the server it says so plainly and makes nothing",
        !none.GetProperty("tool").GetBoolean() && none.GetProperty("problem").GetString()!.Contains("ffmpeg") && none.GetProperty("lastMade").GetInt32() == 0);
    Check("videos: pressing Make The Videos Now clears the 'deleted, do not make again' note", Plugin.Instance.Configuration.TvSkipYear == 0);

    // Two accounts of the data file are accounts on this "server"; nobody else is.
    var userKind = typeof(IUserManager).GetMethod("GetUserById", new[] { typeof(Guid) })!.ReturnType;
    var everybody = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(userKind))!;
    foreach (var (uid, name) in new[] { (uidA!, "bench-one"), (uidB!, "bench-two") })
    {
        var account = Activator.CreateInstance(userKind, name, "a", "b")!;
        userKind.GetProperty("Id")!.SetValue(account, Guid.Parse(uid));
        everybody.Add(account);
    }

    ((UsersStub)(object)users).All = everybody;
    var ffmpeg = Environment.GetEnvironmentVariable("KWW_FFMPEG");
    if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
    {
        Console.WriteLine("SKIP  videos: no ffmpeg was found, so making real videos was not tried (put ffmpeg on the PATH, or set KWW_FFMPEG to it)");
    }
    else
    {
        ((EncoderStub)(object)encoder).Path = ffmpeg;
        Plugin.Instance.Configuration.TvPage = "https://jellyfin.example.tv/KwickWrapped/Web/";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var started = await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make", r => AsAdmin(r));
        var secondAsk = await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make", r => AsAdmin(r));
        var done = await Made(600);
        var making = done.GetProperty("making");
        Check("videos: a real run makes the video for everyone and one for each account on the server, and no more",
            started.R.StatusCode == HttpStatusCode.OK && making.GetProperty("problem").GetString() == "" && making.GetProperty("lastMade").GetInt32() == 3
            && making.GetProperty("lastFailed").GetInt32() == 0 && done.GetProperty("members").GetInt32() == 2 && done.GetProperty("ready").GetInt32() == 2
            && done.GetProperty("everyone").GetBoolean() && done.GetProperty("poster").GetBoolean() && done.GetProperty("files").EnumerateObject().Count(f => f.Name.EndsWith(".mp4")) == 3,
            $"{making.GetRawText()} in {clock.Elapsed.TotalSeconds:0} s");
        Check("videos: asking again while they are being made is refused, not started twice", secondAsk.R.StatusCode == HttpStatusCode.BadRequest);
        var tvDir = Path.Combine(work, "jf", "DataPath", "kwickwrapped", "tv", Y.ToString(CultureInfo.InvariantCulture));
        var everyoneTicks = TvStore.Mp4Ticks(Path.Combine(tvDir, "everyone.mp4")) ?? 0;
        var mineTicks = TvStore.Mp4Ticks(Path.Combine(tvDir, TvStore.FileKey(allNames.First(n => allBlocks[n] == blockA)) + ".mp4")) ?? 0;
        Check("videos: what comes out are real videos of a sensible length, and the work folder is left empty",
            everyoneTicks is > 200_000_000 and < 1_500_000_000 && mineTicks is > 100_000_000 and < 2_000_000_000 && !Directory.Exists(Path.Combine(tvDir, ".making")),
            $"everyone {everyoneTicks / 10_000_000} s, a member {mineTicks / 10_000_000} s");
        var listed = string.Join(" ", Directory.GetFiles(tvDir).Select(Path.GetFileName));
        // (Names of six letters or more that are not themselves a word of the file names.)
        var madeList = File.ReadAllText(Path.Combine(tvDir, "made.json"));
        Check("videos: no account name is in a file name or in the list of what was made",
            !listed.Contains("bench-", StringComparison.OrdinalIgnoreCase)
            && !allNames.Any(n => n.Length >= 6 && n is not ("everyone" or "poster") && !n.All(Uri.IsHexDigit)
                && (listed.Contains(n, StringComparison.OrdinalIgnoreCase) || madeList.Contains(n, StringComparison.OrdinalIgnoreCase))));

        await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make", r => AsAdmin(r));
        var second = (await Made(120)).GetProperty("making");
        Check("videos: a second run makes nothing, because every video is up to date",
            second.GetProperty("lastMade").GetInt32() == 0 && second.GetProperty("lastKept").GetInt32() == 3, second.GetRawText());

        // A video uploaded from a PC is kept as it is, not made again over the top.
        var memberFile = TvStore.FileKey(allNames.First(n => allBlocks[n] == blockA)) + ".mp4";
        var before = new FileInfo(Path.Combine(tvDir, memberFile)).Length;
        var copy = File.ReadAllBytes(Path.Combine(tvDir, "everyone.mp4"));
        var sent = await Send(HttpMethod.Post, $"/KwickWrapped/Tv/Part?year={Y}&name={memberFile}&at=0&size={copy.Length}", r => AsAdmin(r), new ByteArrayContent(copy));
        await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make", r => AsAdmin(r));
        var third = (await Made(120)).GetProperty("making");
        Check("videos: a video uploaded from a PC is kept, not made again over the top",
            sent.R.StatusCode == HttpStatusCode.OK && third.GetProperty("lastMade").GetInt32() == 0 && new FileInfo(Path.Combine(tvDir, memberFile)).Length == copy.Length && copy.Length != before,
            third.GetRawText());

        // Change what the slides say: every video is out of date, and is made again.
        Plugin.Instance.Configuration.Brand = "Bench TV";
        await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make", r => AsAdmin(r));
        await Task.Delay(1500);
        var stopped = await Send(HttpMethod.Post, "/KwickWrapped/Tv/Make/Stop", r => AsAdmin(r));
        var after = JsonDocument.Parse(stopped.Body).RootElement.GetProperty("making");
        Check("videos: changing the name on the slides starts them being made again, and Stop stops it part way",
            !after.GetProperty("running").GetBoolean() && after.GetProperty("problem").GetString()!.StartsWith("Stopped") && after.GetProperty("lastMade").GetInt32() < 3,
            after.GetRawText());
        Plugin.Instance.Configuration.Brand = "";
    }

    // Room on the server, and deleting a year.
    var playsDir = Path.Combine(work, "jf", "DataPath", "kwickwrapped", "plays");
    Directory.CreateDirectory(playsDir);
    File.WriteAllText(Path.Combine(playsDir, $"plays-{Y}-03.jsonl"), new string('x', 3000) + "\n");
    File.WriteAllText(Path.Combine(playsDir, $"past-{Y}.jsonl"), new string('x', 1000) + "\n");
    File.WriteAllText(Path.Combine(playsDir, $"past-{Y}.json"), "{}");
    File.WriteAllText(Path.Combine(playsDir, $"plays-{Y + 1}-01.jsonl"), new string('x', 500) + "\n");
    JsonElement Row(JsonElement s, int year) => s.GetProperty("years").EnumerateArray().FirstOrDefault(y => y.GetProperty("year").GetInt32() == year);
    var room = JsonDocument.Parse((await Send(HttpMethod.Get, "/KwickWrapped/Storage", r => AsAdmin(r))).Body).RootElement.Clone();
    var thisYear = Row(room, Y);
    Check("storage: each year's room is listed: its videos, play records and numbers",
        thisYear.ValueKind == JsonValueKind.Object && thisYear.GetProperty("showing").GetBoolean() && thisYear.GetProperty("playFiles").GetInt32() >= 3
        && thisYear.GetProperty("playBytes").GetInt64() > 4000 && thisYear.GetProperty("dataBytes").GetInt64() > 100
        && Row(room, Y + 1).ValueKind == JsonValueKind.Object && room.GetProperty("bytes").GetInt64() >= thisYear.GetProperty("bytes").GetInt64(),
        room.GetRawText().Length > 600 ? room.GetRawText()[..600] : room.GetRawText());
    Check("storage: it holds sizes and counts only, never an account's name",
        !allNames.Any(n => n.Length >= 6 && n is not ("upload" or "videos" or "making" or "showing" or "counting" or "videoBytes" or "playFiles" or "playBytes" or "lookBytes" or "dataBytes")
            && room.GetRawText().Contains("\"" + n + "\"", StringComparison.OrdinalIgnoreCase)));
    Check("storage: a year that is not a year, or no word on what to delete, deletes nothing",
        (await Send(HttpMethod.Delete, $"/KwickWrapped/Storage/{Y}", r => AsAdmin(r))).R.StatusCode == HttpStatusCode.BadRequest
        && (await Send(HttpMethod.Delete, $"/KwickWrapped/Storage/{Y}?what=everything", r => AsAdmin(r))).R.StatusCode == HttpStatusCode.BadRequest
        && (await Send(HttpMethod.Delete, "/KwickWrapped/Storage/1999?what=all", r => AsAdmin(r))).R.StatusCode == HttpStatusCode.BadRequest
        && File.Exists(Path.Combine(playsDir, $"plays-{Y}-03.jsonl")));

    var noVideos = JsonDocument.Parse((await Send(HttpMethod.Delete, $"/KwickWrapped/Storage/{Y}?what=videos", r => AsAdmin(r))).Body).RootElement.Clone();
    var stillLoaded = JsonDocument.Parse((await Send(HttpMethod.Get, "/KwickWrapped/Status", r => AsAdmin(r))).Body).RootElement.GetProperty("loaded").GetBoolean();
    Check("storage: deleting a year's videos removes only the videos, and they are not made again by themselves",
        Row(noVideos, Y).GetProperty("videos").GetInt32() == 0 && Row(noVideos, Y).GetProperty("videoBytes").GetInt64() == 0 && stillLoaded
        && File.Exists(Path.Combine(playsDir, $"plays-{Y}-03.jsonl")) && Plugin.Instance.Configuration.TvSkipYear == Y
        && !Directory.Exists(Path.Combine(work, "jf", "DataPath", "kwickwrapped", "tv", Y.ToString(CultureInfo.InvariantCulture))));

    var gone = JsonDocument.Parse((await Send(HttpMethod.Delete, $"/KwickWrapped/Storage/{Y}?what=all", r => AsAdmin(r))).Body).RootElement.Clone();
    var loadedYear = JsonDocument.Parse((await Send(HttpMethod.Get, "/KwickWrapped/Status", r => AsAdmin(r))).Body).RootElement;
    Check("storage: deleting everything for a year removes its videos, play records, counts and numbers, and leaves other years alone",
        Row(gone, Y).ValueKind == JsonValueKind.Undefined && Row(gone, Y + 1).ValueKind == JsonValueKind.Object
        && !File.Exists(Path.Combine(playsDir, $"plays-{Y}-03.jsonl")) && !File.Exists(Path.Combine(playsDir, $"past-{Y}.jsonl")) && !File.Exists(Path.Combine(playsDir, $"past-{Y}.json"))
        && File.Exists(Path.Combine(playsDir, $"plays-{Y + 1}-01.jsonl"))
        && (!loadedYear.GetProperty("loaded").GetBoolean() || loadedYear.GetProperty("year").GetInt32() != Y)
        && (await Send(HttpMethod.Get, "/KwickWrapped/Me", r => AsUser(r, uidA!))).R.StatusCode == HttpStatusCode.NotFound,
        gone.GetRawText().Length > 400 ? gone.GetRawText()[..400] : gone.GetRawText());
}

await app.StopAsync();
Console.WriteLine();
Console.WriteLine($"{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

// Two pieces of JSON compared by meaning (5 and 5.0 are the same number; the order of names in an
// object does not matter). Null when they are the same, else where they first differ.
static string? Diff(JsonElement a, JsonElement b, string path)
{
    if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
    {
        return a.GetDecimal() == b.GetDecimal() ? null : $"{path}: {a.GetRawText()} (tool) vs {b.GetRawText()} (plugin)";
    }

    if (a.ValueKind != b.ValueKind)
    {
        return $"{path}: {a.ValueKind} (tool) vs {b.ValueKind} (plugin)";
    }

    switch (a.ValueKind)
    {
        case JsonValueKind.Object:
            var mine = b.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            foreach (var p in a.EnumerateObject())
            {
                if (!mine.Remove(p.Name, out var other)) { return $"{path}/{p.Name}: only the tool has it"; }
                if (Diff(p.Value, other, path + "/" + p.Name) is { } d) { return d; }
            }

            return mine.Count == 0 ? null : $"{path}/{mine.Keys.First()}: only the plugin has it";
        case JsonValueKind.Array:
            if (a.GetArrayLength() != b.GetArrayLength()) { return $"{path}: {a.GetArrayLength()} items (tool) vs {b.GetArrayLength()} (plugin)"; }
            for (var i = 0; i < a.GetArrayLength(); i++)
            {
                if (Diff(a[i], b[i], $"{path}[{i}]") is { } d) { return d; }
            }

            return null;
        case JsonValueKind.String:
            return a.GetString() == b.GetString() ? null : $"{path}: \"{a.GetString()}\" (tool) vs \"{b.GetString()}\" (plugin)";
        default:
            return null;
    }
}

// ---------------------------------------------------------------- stand-in classes
public class PathsStub : DispatchProxy
{
    public string Root = "";

    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        if (m!.ReturnType == typeof(string))
        {
            var dir = Path.Combine(Root, m.Name.StartsWith("get_", StringComparison.Ordinal) ? m.Name[4..] : m.Name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        return m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    }
}

public class XmlStub : DispatchProxy
{
    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        if (m!.ReturnType == typeof(object) && a is { Length: > 0 } && a[0] is Type t)
        {
            return Activator.CreateInstance(t);
        }

        return m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    }
}

public class UsersStub : DispatchProxy
{
    public Func<Guid, object?>? Lookup;

    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        if (m!.Name == "GetUserById" && Lookup is not null && a is { Length: 1 } && a[0] is Guid id)
        {
            return Lookup(id);
        }

        if (m.Name == "GetUsers")
        {
            // Every account on the server: none, unless a test lists some.
            return All ?? Activator.CreateInstance(typeof(List<>).MakeGenericType(m.ReturnType.GetGenericArguments()[0]));
        }

        return m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    }

    public object? All;
}

/// <summary>Stand-in for Jellyfin's video tool: it only knows where ffmpeg is (nowhere, until a test says).</summary>
public class EncoderStub : DispatchProxy
{
    public string Path = "";

    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        if (m!.Name == "get_EncoderPath")
        {
            return Path;
        }

        return m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    }
}

public class NullStub : DispatchProxy
{
    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        return m!.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
    }
}

/// <summary>Stand-in for Jellyfin's sign-in: the test says who is calling with two headers.</summary>
public class TestAuth : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers["X-Test-User"].ToString();
        var admin = Request.Headers["X-Test-Admin"].ToString() == "1";
        if (user.Length == 0 && !admin)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.Role, admin ? "Administrator" : "User"),
            // Jellyfin gives an API key an empty user id.
            new("Jellyfin-UserId", user.Length == 0 ? Guid.Empty.ToString("N") : user)
        };
        var identity = new ClaimsIdentity(claims, "Test");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
    }
}
