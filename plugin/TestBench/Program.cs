// Test bench for the built KwickWrapped plugin. Runs the real plugin dll on a small real web
// server (Kestrel, 127.0.0.1 only) with stand-ins for Jellyfin's sign-in and user list.
// It never prints an account name.
//
//   dotnet harness.dll <data file> <empty work folder> <folder with the master kwickwrapped.js/.css>

using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Jellyfin.Plugin.KwickWrapped;
using Jellyfin.Plugin.KwickWrapped.Data;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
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

await app.StopAsync();
Console.WriteLine();
Console.WriteLine($"{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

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
