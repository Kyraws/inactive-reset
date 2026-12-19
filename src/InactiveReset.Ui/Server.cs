using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InactiveReset.Core;

namespace InactiveReset.Ui;

/// <summary>
/// A local HTTP front end.
///
/// Uses the shared Core services through PlacementRunner. Front-end
/// orchestration still differs from the CLI. Built on <see cref="HttpListener"/>
/// with loopback binding and no web-framework dependency.
///
/// Bound to loopback only. This exposes memory writes to the game; it has no
/// business listening on anything routable.
/// </summary>
public sealed class Server(string offsetDirectory, string dataDirectory, int port, string? uiSourceDirectory = null)
{
    private readonly UiAssets _assets = new(uiSourceDirectory);
    private readonly TelemetryTimeline _timeline = new(dataDirectory);
    private readonly TelemetryRecorder _recorder = new(offsetDirectory, dataDirectory);
    private readonly CancellationTokenSource _recorderCancellation = new();
    private Task? _recording;
    private readonly bool _recordingEnabled = true;
    private readonly PlacementRunner _runner = new(offsetDirectory, dataDirectory);
    private readonly LabPreferencesStore _labPreferences = new(dataDirectory);
    private readonly CircuitMapStore _maps = new(dataDirectory, id => new LmuSessionClient(dataDirectory: dataDirectory).TrackMapAsync(id));
    private readonly OfficialSessionsStore _officialSessions = new(dataDirectory, new LmuSessionClient(dataDirectory: dataDirectory).AuthenticationTicketAsync);
    private readonly LmuBrandAssets _brandAssets = new(() => Path.Combine(GameLauncher.Locate(dataDirectory).Root, "Bin", "UI.zip"));

    internal Server(PlacementRunner runner, string dataDirectory, int port, OfficialSessionsStore? officialSessions = null, string? uiSourceDirectory = null) : this("unused", dataDirectory, port, uiSourceDirectory)
    { _runner = runner; _maps = new(dataDirectory, runner.TrackMapAsync); _recordingEnabled = false; if (officialSessions is not null) _officialSessions = officialSessions; }

    public string Url => $"http://127.0.0.1:{port}/";
    public async Task StopAsync()
    {
        _recorderCancellation.Cancel();
        await _runner.StopAsync().ConfigureAwait(false);
        if (_recording is not null) await _recording.ConfigureAwait(false);
    }

    public async Task RunAsync(CancellationToken cancellation)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add(Url);

        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw new InvalidOperationException(
                $"cannot listen on {Url}: {ex.Message}. Another instance may already be running.", ex);
        }

        Console.WriteLine($"Inactive Reset UI on {Url}");
        Console.WriteLine("Ctrl+C to stop.");

        using var registration = cancellation.Register(() => listener.Abort());
        using var recorderRegistration = cancellation.Register(() => _recorderCancellation.Cancel());
        if (_recordingEnabled) _recording = _recorder.RunAsync(_recorderCancellation.Token);
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception) when (cancellation.IsCancellationRequested)
                {
                    break;
                }

                _ = Task.Run(() => Handle(context), CancellationToken.None);
            }
        }
        finally
        {
            // The process must stay alive until a placement has restored its
            // temporary writes, including when the console server is cancelled.
            await StopAsync().ConfigureAwait(false);
        }
    }

    private async Task Handle(HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";
            var isGet = context.Request.HttpMethod == "GET";
            if (_assets.LiveReload && isGet) context.Response.Headers["Cache-Control"] = "no-store";
            if (path == "/__dev/ui-version")
            {
                if (_assets.LiveReload && isGet) SendText(context, _assets.Revision(), "text/plain");
                else { context.Response.StatusCode = 404; context.Response.Close(); }
                return;
            }
            if (path == "/api/recordings/status" && context.Request.HttpMethod == "GET")
            { SendText(context, JsonSerializer.Serialize(_recorder.Status), "application/json"); return; }
            if (path == "/api/track-maps" && context.Request.HttpMethod == "GET")
            { SendJson(context, new JsonObject { ["tracks"] = _maps.List() }); return; }
            if (path == "/api/track-map" && context.Request.HttpMethod == "GET")
            {
                SendJson(context, await _maps.ReadAsync(context.Request.QueryString["id"] ?? "", context.Request.QueryString["refresh"] == "true"));
                return;
            }
            if (path.StartsWith("/api/brands/", StringComparison.Ordinal) && context.Request.HttpMethod == "GET")
            {
                string? logo;
                try { logo = _brandAssets.Read(Uri.UnescapeDataString(path[12..]), context.Request.QueryString["theme"] == "daylight"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or GateException or GameInstallException) { logo = null; }
                if (logo is null) context.Response.StatusCode = 404;
                SendText(context, logo ?? "", "image/svg+xml");
                return;
            }
            if (path == "/api/artwork" && context.Request.HttpMethod == "GET")
            {
                byte[]? artwork;
                try { artwork = _brandAssets.ReadImage(context.Request.QueryString["kind"] ?? "", context.Request.QueryString["key"] ?? ""); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or GateException or GameInstallException) { artwork = null; }
                if (artwork is null)
                {
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    return;
                }
                context.Response.ContentType = "image/webp";
                context.Response.ContentLength64 = artwork.Length;
                context.Response.Headers["Cache-Control"] = "private, max-age=3600";
                await context.Response.OutputStream.WriteAsync(artwork);
                context.Response.Close();
                return;
            }
            var readOnly = path is "/" or "/app.css" or "/session.js" or "/lab" or "/lab.css" or "/lab.workspace.css" or "/Fonts/AnonymousPro.woff2" or "/Fonts/Audiowide.woff2" or "/Fonts/Roboto.woff2" or "/Fonts/Inter.woff2" or "/Fonts/Syne.woff2" or "/Fonts/SpaceGrotesk.woff2" or "/lab.workspace.js" or "/lab.js" or "/lab.official.js" or "/lab.inputs.js" or "/lab.race.svg" or "/inactive-reset.svg" or "/practice.js" or "/api/recordings/list" or "/api/recordings/laps" or "/api/recordings/lap" or "/api/state" or "/api/session/setup" or "/api/session/catalog" or "/api/vehicle-models" or "/api/session/state" or "/api/official-sessions" || path == "/api/lab/preferences" && context.Request.HttpMethod == "GET";
            if (context.Request.HttpMethod != (readOnly ? "GET" : "POST") ||
                (!readOnly && context.Request.ContentType?.Split(';')[0].Trim() != "application/json"))
            {
                context.Response.StatusCode = 400;
                SendJson(context, new JsonObject { ["error"] = "invalid request method or content type" });
                return;
            }
            switch (path)
            {
                case "/":
                case "/lab":
                    SendHtml(context, _assets.ReadPage());
                    break;
                case "/lab.css":
                    SendText(context, _assets.Read("Lab.css"), "text/css");
                    break;
                case "/lab.workspace.css":
                    SendText(context, _assets.Read("Lab.workspace.css"), "text/css");
                    break;
                case "/Fonts/AnonymousPro.woff2":
                case "/Fonts/Audiowide.woff2":
                case "/Fonts/Roboto.woff2":
                case "/Fonts/Inter.woff2":
                case "/Fonts/Syne.woff2":
                case "/Fonts/SpaceGrotesk.woff2":
                    using (var font = UiAssets.Open(Path.GetFileName(path)))
                    {
                        context.Response.ContentType = "font/woff2";
                        context.Response.ContentLength64 = font.Length;
                        await font.CopyToAsync(context.Response.OutputStream);
                        context.Response.Close();
                    }
                    break;
                case "/lab.workspace.js":
                    SendText(context, _assets.Read("Lab.workspace.js"), "text/javascript");
                    break;
                case "/lab.js":
                    SendText(context, _assets.Read("Lab.js"), "text/javascript");
                    break;
                case "/lab.inputs.js":
                    SendText(context, _assets.Read("Lab.inputs.js"), "text/javascript");
                    break;
                case "/lab.official.js":
                    SendText(context, _assets.Read("Lab.official.js"), "text/javascript");
                    break;
                case "/api/official-sessions":
                    SendJson(context, _officialSessions.Read());
                    break;
                case "/api/official-sessions/refresh":
                    SendJson(context, await _officialSessions.RefreshAsync());
                    break;
                case "/inactive-reset.svg":
                    SendText(context, _assets.Read("InactiveReset.svg"), "image/svg+xml");
                    break;
                case "/lab.race.svg":
                    SendText(context, _assets.Read("Lab.race.svg"), "image/svg+xml");
                    break;
                case "/practice.js":
                    SendText(context, _assets.Read("Practice.js"), "text/javascript");
                    break;
                case "/api/lab/preferences":
                    if (context.Request.HttpMethod == "GET") SendJson(context, _labPreferences.Read());
                    else
                    {
                        if (context.Request.ContentLength64 > 512_000) throw new GateException("The Lab preferences file is too large.");
                        SendJson(context, _labPreferences.Write(ReadBody(context)));
                    }
                    break;
                case "/app.css":
                    SendText(context, _assets.Read("App.css"), "text/css");
                    break;
                case "/session.js":
                    SendText(context, _assets.Read("Session.js"), "text/javascript");
                    break;
                case "/api/session/setup":
                    SendJson(context, await _runner.SessionSetupAsync());
                    break;
                case "/api/session/catalog":
                    SendJson(context, await _runner.SessionCatalogAsync());
                    break;
                case "/api/vehicle-models":
                    SendText(context, JsonSerializer.Serialize(VehicleCatalog.Models), "application/json");
                    break;
                case "/api/session/state":
                    SendJson(context, await _runner.SessionNavigationAsync());
                    break;
                case "/api/session/action":
                    SendJson(context, await _runner.SessionActionAsync(ReadBody(context)));
                    break;
                case "/api/state":
                    var state = _runner.State();
                    state["recorder"] = JsonSerializer.SerializeToNode(_recorder.Status,
                        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                    SendJson(context, state);
                    break;
                case "/api/rules":
                    SendJson(context, _runner.SetRules(ReadBody(context)));
                    break;
                case "/api/place":
                    SendJson(context, _runner.StartPlace(ReadBody(context)));
                    break;
                case "/api/tyres/preview":
                    SendJson(context, _runner.TyrePreview(ReadBody(context)));
                    break;
                case "/api/tyres":
                    SendJson(context, _runner.StartTyres(ReadBody(context)));
                    break;
                case "/api/cancel":
                    SendJson(context, _runner.CancelPlace());
                    break;
                case "/api/launch":
                    SendJson(context, _runner.Launch(ReadBody(context)));
                    break;
                case "/api/recordings/list":
                    SendText(context, JsonSerializer.Serialize(_timeline.List()), "application/json");
                    break;
                case "/api/recordings/laps":
                    SendText(context, JsonSerializer.Serialize(_timeline.ListLaps()), "application/json");
                    break;
                case "/api/recordings/lap":
                    SendText(context, JsonSerializer.Serialize(_timeline.LapPoints(context.Request.QueryString["id"] ?? "")), "application/json");
                    break;
                case "/api/recordings/select":
                    var selectionBody = ReadBody(context);
                    var selected = _timeline.Select(
                        selectionBody["recording"]?.GetValue<string>() ?? "",
                        timestamp: selectionBody["timestamp"]?.GetValue<double>(),
                        sequence: selectionBody["sequence"]?.GetValue<long>());
                    SendText(context, JsonSerializer.Serialize(selected), "application/json");
                    break;
                case "/api/capture":
                    SendJson(context, _runner.Capture(ReadBody(context)));
                    break;
                case "/api/checkpoints/manage":
                    SendJson(context, _runner.ManageCheckpoint(ReadBody(context)));
                    break;
                default:
                    context.Response.StatusCode = 404;
                    SendJson(context, new JsonObject { ["error"] = "not found" });
                    break;
            }
        }
        catch (Exception ex)
        {
            try
            {
                context.Response.StatusCode = 500;
                SendJson(context, new JsonObject
                {
                    ["error"] = ex.Message,
                    ["kind"] = ex.GetType().Name,
                });
            }
            catch (Exception)
            {
                // The client is gone. Nothing useful left to say.
            }
        }
    }

    private static JsonObject ReadBody(HttpListenerContext context)
    {
        if (context.Request.HttpMethod != "POST")
        {
            return [];
        }
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        var body = reader.ReadToEnd();
        return string.IsNullOrWhiteSpace(body)
            ? []
            : JsonNode.Parse(body)?.AsObject() ?? [];
    }

    private static void SendJson(HttpListenerContext context, JsonNode node)
    {
        var bytes = Encoding.UTF8.GetBytes(node.ToJsonString());
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes);
        context.Response.Close();
    }

    private static void SendHtml(HttpListenerContext context, string html) => SendText(context, html, "text/html");

    private static void SendText(HttpListenerContext context, string text, string type)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        context.Response.ContentType = type + "; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes);
        context.Response.Close();
    }
}
