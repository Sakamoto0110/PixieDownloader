using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Pixie.Clearance.Cookies;
using Pixie.Clearance.Detection;

namespace Pixie.Clearance.Verification;

/// <summary>What the window hands back: the site's cookies as the browser holds them, and the browser's User-Agent.</summary>
internal sealed record CapturedSession(IReadOnlyList<CookieLine> Cookies, string UserAgent);

/// <summary>
/// The prompt, then the site. The browser is WebView2 with its profile in <c>local\webview</c>. Once open, it polls
/// the site's cookies every second: a <c>cf_clearance</c> that wasn't there when the page opened (or changed) means
/// Cloudflare let the user through, so the window takes the cookies and closes by itself. A site without Cloudflare
/// (a login) never sets one — that's what "Pronto" is for. <see cref="Captured"/> is raised once, then the window closes.
/// </summary>
internal sealed partial class VerifyWindow : Window
{
    private const string ClearanceCookie = "cf_clearance";

    private readonly string _url;
    private readonly string _site;
    private readonly LocalPaths _paths;
    private readonly Action<string> _logError;

    private WebView2? _web;
    private DispatcherTimer? _poll;
    private string? _clearanceAtOpen;
    private string _userAgent = "";
    private bool _capturing;
    private bool _closed;

    public VerifyWindow(string url, string site, CookieError error, bool afterRecentCapture, LocalPaths paths, Action<string> logError)
    {
        InitializeComponent();
        _url = url;
        _site = site;
        _paths = paths;
        _logError = logError;

        PromptText.Text = afterRecentCapture
            ? $"{site} continua barrando o yt-dlp, mesmo com os cookies de agora há pouco: {error.Summary}."
            : $"{site} barrou o yt-dlp: {error.Summary}.";
        PromptHint.Text = "Abra o site aqui e passe na verificação. Os cookies vão pra local\\cookies.txt, o User-Agent desta janela vai pras opções avançadas, e o app tenta de novo o que falhou.";
        BrowserSite.Text = site;
        BrowserStatus.Text = "Abrindo o navegador…";

        SourceInitialized += (_, _) => UseDarkTitleBar();
        Closed += OnClosed;
    }

    /// <summary>Raised once, when the cookies were taken; the window closes right after.</summary>
    public event EventHandler<CapturedSession>? Captured;

    /// <summary>The user chose "Agora não".</summary>
    public bool Muted { get; private set; }

    private void OnNotNow(object sender, RoutedEventArgs e)
    {
        Muted = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnDone(object sender, RoutedEventArgs e) => _ = CaptureAsync();

    private void OnVerify(object sender, RoutedEventArgs e)
    {
        PromptPanel.Visibility = Visibility.Collapsed;
        BrowserBar.Visibility = Visibility.Visible;
        BrowserHost.Visibility = Visibility.Visible;
        Title = $"Verificação — {_site}";
        SizeToContent = SizeToContent.Manual;
        ResizeMode = ResizeMode.CanResize;
        Width = 1000;
        Height = 740;
        CenterOnOwner();
        _ = StartBrowserAsync();
    }

    private async Task StartBrowserAsync()
    {
        try
        {
            WebView2Setup.UseBundledLoader();
            Directory.CreateDirectory(_paths.BrowserProfile);
            var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: _paths.BrowserProfile);
            if (_closed)
                return;

            _web = new WebView2();
            BrowserHost.Child = _web;
            await _web.EnsureCoreWebView2Async(environment);
            if (_closed)
                return;

            _userAgent = _web.CoreWebView2.Settings.UserAgent;
            _clearanceAtOpen = await ReadClearanceAsync();   // the profile keeps old ones: only a new value means "passed"
            _web.CoreWebView2.Navigate(_url);

            BrowserStatus.Text = "Passe na verificação do site. Com Cloudflare a janela fecha sozinha quando liberar; num login, clique em Pronto.";
            DoneButton.IsEnabled = true;
            _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _poll.Tick += OnPoll;
            _poll.Start();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            BrowserStatus.Text = "O WebView2 Runtime do Windows não está instalado, e sem ele o site não abre aqui. Ele vem com o Windows 11 e com o Edge.";
        }
        catch (Exception ex)
        {
            BrowserStatus.Text = $"Não deu pra abrir o navegador: {ex.Message}";
            _logError($"janela de verificação de {_site}: {ex.Message}");
        }
    }

    private async void OnPoll(object? sender, EventArgs e)
    {
        if (_capturing || _closed || _web?.CoreWebView2 is null)
            return;
        try
        {
            var clearance = await ReadClearanceAsync();
            if (clearance is null || clearance == _clearanceAtOpen)
                return;
            _capturing = true;
            _poll?.Stop();
            BrowserStatus.Text = "Liberado. Guardando os cookies…";
            await Task.Delay(1500);   // the page reloads past the challenge and sets the rest of its cookies
            await CaptureAsync();
        }
        catch (Exception)
        {
            // The page was navigating under the query; the next tick asks again.
        }
    }

    private async Task CaptureAsync()
    {
        if (_closed || _web?.CoreWebView2 is null)
            return;
        _capturing = true;
        _poll?.Stop();
        try
        {
            var cookies = new Dictionary<string, CookieLine>(StringComparer.Ordinal);
            foreach (var uri in CookieTargets())
                foreach (var cookie in await _web.CoreWebView2.CookieManager.GetCookiesAsync(uri))
                {
                    var line = ToLine(cookie);
                    cookies[line.Key] = line;
                }
            if (_closed)
                return;
            if (cookies.Count == 0)
            {
                BrowserStatus.Text = "O site ainda não deixou nenhum cookie. Termine a verificação (ou o login) e clique em Pronto.";
                _capturing = false;
                _poll?.Start();
                return;
            }
            Captured?.Invoke(this, new CapturedSession([.. cookies.Values], _userAgent));
            Close();
        }
        catch (Exception ex)
        {
            BrowserStatus.Text = $"Não deu pra ler os cookies: {ex.Message}";
            _logError($"cookies de {_site}: {ex.Message}");
            _capturing = false;
            _poll?.Start();
        }
    }

    private async Task<string?> ReadClearanceAsync()
    {
        foreach (var uri in CookieTargets())
            foreach (var cookie in await _web!.CoreWebView2.CookieManager.GetCookiesAsync(uri))
                if (cookie.Name == ClearanceCookie)
                    return cookie.Value;
        return null;
    }

    // The URL that failed and wherever the page is now (a redirect to www. or a login host): the cookies of both.
    private IEnumerable<string> CookieTargets()
    {
        yield return _url;
        if (_web?.Source is { } now && (now.Scheme == Uri.UriSchemeHttp || now.Scheme == Uri.UriSchemeHttps)
            && !string.Equals(now.AbsoluteUri, _url, StringComparison.OrdinalIgnoreCase))
            yield return now.AbsoluteUri;
    }

    private static CookieLine ToLine(CoreWebView2Cookie c)
        => new(c.Domain, c.Path, c.IsSecure,
               c.IsSession ? 0 : new DateTimeOffset(c.Expires.ToUniversalTime()).ToUnixTimeSeconds(),
               c.Name, c.Value, c.IsHttpOnly);

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _poll?.Stop();
        _web?.Dispose();
    }

    private void CenterOnOwner()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        var (cx, cy) = Owner is { } o && o.WindowState != WindowState.Minimized
            ? (o.Left + o.ActualWidth / 2, o.Top + o.ActualHeight / 2)
            : (area.Left + area.Width / 2, area.Top + area.Height / 2);
        Left = Math.Clamp(cx - Width / 2, area.Left, area.Right - Width);
        Top = Math.Clamp(cy - Height / 2, area.Top, area.Bottom - Height);
    }

    // The app's own window is dark; a white title bar on this one would look like another program.
    private void UseDarkTitleBar()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var on = 1;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref on, sizeof(int));
    }

    private const int DwmUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
