using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace AppBureau.Games;

/// <summary>
/// Lecteur des vidéos de présentation des objets Fortnite (vidéos YouTube de créateurs, dont
/// fortnite-api.com donne l'identifiant). YouTube exige une page d'origine : la vidéo est intégrée dans une
/// petite page locale servie sous https://games.manage-everything.local/.
/// </summary>
internal static class ShowcasePlayer
{
    private const string Host = "games.manage-everything.local";

    private static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManageEverything", "WebView2");

    private const string Page = """
        <!doctype html>
        <html><head><meta charset="utf-8"><meta name="referrer" content="strict-origin-when-cross-origin">
        <style>html,body{margin:0;height:100%;background:#000;overflow:hidden}iframe{border:0;width:100%;height:100%}</style>
        </head><body><script>
        const id = new URLSearchParams(location.search).get('v') || '';
        const f = document.createElement('iframe');
        f.allow = 'autoplay; encrypted-media; picture-in-picture; fullscreen';
        f.allowFullscreen = true;
        f.referrerPolicy = 'strict-origin-when-cross-origin';
        f.src = 'https://www.youtube-nocookie.com/embed/' + encodeURIComponent(id)
              + '?autoplay=1&loop=1&playlist=' + encodeURIComponent(id) + '&rel=0&modestbranding=1&playsinline=1';
        document.body.appendChild(f);
        </script></body></html>
        """;

    private const string ClipPage = """
        <!doctype html>
        <html><head><meta charset="utf-8">
        <style>html,body{margin:0;height:100%;background:#000;overflow:hidden}video{width:100%;height:100%;object-fit:contain}</style>
        </head><body><script>
        const v = document.createElement('video');
        v.src = new URLSearchParams(location.search).get('src') || '';
        v.autoplay = true; v.loop = true; v.controls = true; v.playsInline = true;
        document.body.appendChild(v);
        </script></body></html>
        """;

    private static Task<CoreWebView2Environment>? _environment;

    /// <summary>Environnement WebView2 partagé de l'app (un seul dossier de données).</summary>
    public static Task<CoreWebView2Environment> EnvironmentAsync() =>
        _environment ??= CoreWebView2Environment.CreateWithOptionsAsync(null, DataFolder,
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required" }).AsTask();

    /// <summary>Prépare le WebView2 (une fois par contrôle) : dossier de données à part, lecture auto permise.</summary>
    public static async Task InitializeAsync(WebView2 view)
    {
        if (view.CoreWebView2 is not null)
            return;

        await view.EnsureCoreWebView2Async(await EnvironmentAsync());

        var core = view.CoreWebView2!;
        // Pages servies depuis la mémoire : le mappage vers un dossier renvoyait ERR_ACCESS_DENIED.
        core.AddWebResourceRequestedFilter($"https://{Host}/*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += (_, e) =>
        {
            var html = new Uri(e.Request.Uri).AbsolutePath switch
            {
                "/player.html" => Page,
                "/clip.html" => ClipPage,
                _ => null,
            };
            if (html is null)
                return;
            var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)).AsRandomAccessStream();
            e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: text/html; charset=utf-8");
        };
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        // Un clic sur « Regarder sur YouTube » ouvre le navigateur au lieu d'une fenêtre dans l'app.
        core.NewWindowRequested += async (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
                await Windows.System.Launcher.LaunchUriAsync(uri);
        };
    }

    public static async Task PlayAsync(WebView2 view, string videoId)
    {
        await InitializeAsync(view);
        view.CoreWebView2.Navigate($"https://{Host}/player.html?v={Uri.EscapeDataString(videoId)}");
    }

    /// <summary>Lit une vidéo mp4 (aperçu d'un skin Valorant), en boucle.</summary>
    public static async Task PlayClipAsync(WebView2 view, string url)
    {
        await InitializeAsync(view);
        view.CoreWebView2.Navigate($"https://{Host}/clip.html?src={Uri.EscapeDataString(url)}");
    }

    /// <summary>Coupe la vidéo (et le son).</summary>
    public static void Stop(WebView2 view)
    {
        if (view.CoreWebView2 is not null)
            view.CoreWebView2.Navigate("about:blank");
    }

    public static Uri YouTubeUri(string videoId) => new($"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}");
}
