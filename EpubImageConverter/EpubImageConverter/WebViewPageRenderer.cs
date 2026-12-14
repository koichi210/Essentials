using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EpubImageConverter
{
    /// <summary>
    /// 文字・固定レイアウトのページを WebView2(Edge)で描いてPNGにする。
    /// 画面の大きさはDevToolsの端末エミュレーション(Emulation.setDeviceMetricsOverride)で決めるので、
    /// プレビュー欄の大きさや画面の拡大率(DPI)に関係なく、指定したピクセル数ちょうどのPNGになる。
    ///
    /// 文字のページは、本文(body)をページの大きさの段組み(CSSのcolumns)にして、1段=1ページとして順に撮る。
    /// 横書きは段が右へ、縦書き(vertical-rl)は段が下へ並ぶので、その向きにスクロールしながら撮る。
    ///
    /// 本の中のスクリプトは動かさず、本の外(インターネット)への読み込みもすべて止める
    /// </summary>
    internal sealed class WebViewPageRenderer : IPageRenderer
    {
        // 展開した本を見せる仮のホスト名(本の外へは出ない)
        private const string _bookHost = "book.epubtopng.invalid";
        private const int _navigationTimeoutMs = 60000;
        // 1つの章が異常に長いときの歯止め(これを超えたら失敗にする)
        private const int _maxPagesPerItem = 5000;
        // 本の書体の読み込み待ち(来なければ代わりの書体のまま撮る)
        private const int _fontTimeoutMs = 5000;
        private const int _pollIntervalMs = 50;

        private readonly WebView2 _view;
        private readonly string _userDataFolder;
        private CoreWebView2Environment _environment;
        private CoreWebView2 _core;

        public WebViewPageRenderer(WebView2 view, string userDataFolder)
        {
            _view = view;
            _userDataFolder = userDataFolder;
        }

        public async Task InitializeAsync()
        {
            if (_core != null)
            {
                return;
            }
            _environment = await CoreWebView2Environment.CreateAsync(null, _userDataFolder);
            await _view.EnsureCoreWebView2Async(_environment);
            _core = _view.CoreWebView2;

            CoreWebView2Settings settings = _core.Settings;
            settings.IsScriptEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;

            _core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            _core.WebResourceRequested += Core_WebResourceRequested;
        }

        // 本の外(http/https/file など)への読み込みは止める。data: と本の中(仮のホスト)だけ通す
        private void Core_WebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            Uri uri;
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out uri))
            {
                return;
            }
            if (uri.Scheme == "data" || uri.Scheme == "blob" || uri.Scheme == "about")
            {
                return;
            }
            if (string.Equals(uri.Host, _bookHost, StringComparison.OrdinalIgnoreCase) && uri.Scheme == Uri.UriSchemeHttps)
            {
                return;
            }
            e.Response = _environment.CreateWebResourceResponse(null, 403, "Blocked", "");
        }

        public Task OpenBookAsync(string bookFolder)
        {
            EnsureInitialized();
            try
            {
                _core.ClearVirtualHostNameToFolderMapping(_bookHost);
            }
            catch (ArgumentException)
            {
                // まだ登録していない
            }
            _core.SetVirtualHostNameToFolderMapping(_bookHost, bookFolder, CoreWebView2HostResourceAccessKind.Deny);
            return Task.CompletedTask;
        }

        public async Task CloseBookAsync()
        {
            if (_core == null)
            {
                return;
            }
            try
            {
                // 作業フォルダを消せるように、本のページを閉じておく
                await NavigateAsync("about:blank", CancellationToken.None);
                _core.ClearVirtualHostNameToFolderMapping(_bookHost);
            }
            catch (Exception ex) when (ex is RenderException || ex is ArgumentException || ex is COMException)
            {
                // 片付けの失敗は変換結果に関係ない
            }
        }

        public async Task RenderAsync(EpubPage page, RenderOptions options, Func<byte[], Task> onPage, CancellationToken token)
        {
            EnsureInitialized();
            string url = "https://" + _bookHost + "/" + string.Join("/", page.ContentPath.Split('/').Select(Uri.EscapeDataString));

            if (page.Kind == PageKind.Fixed)
            {
                int width = page.ViewportWidth > 0 ? page.ViewportWidth : options.PageWidth;
                int height = page.ViewportHeight > 0
                    ? page.ViewportHeight
                    : (page.ViewportWidth > 0 ? (int)Math.Round((double)options.PageHeight * width / options.PageWidth) : options.PageHeight);
                await SetViewportAsync(width, height);
                await NavigateAsync(url, token);
                await EvaluateAsync(BuildFixedScript());
                await WaitForFontsAsync(token);
                await onPage(await CaptureAsync());
                return;
            }

            await SetViewportAsync(options.PageWidth, options.PageHeight);
            await NavigateAsync(url, token);
            await EvaluateAsync(BuildPaginateStyleScript(options));
            await WaitForFontsAsync(token);
            JToken layout = await EvaluateAsync(BuildCountPagesScript(options));
            int pages = layout?.Value<int?>("pages") ?? 1;
            bool vertical = layout?.Value<bool?>("vertical") ?? false;
            if (pages > _maxPagesPerItem)
            {
                throw new RenderException(page.ContentPath + " が " + pages + " ページになり、多すぎるので中止しました");
            }

            for (int i = 0; i < pages; i++)
            {
                token.ThrowIfCancellationRequested();
                if (i > 0)
                {
                    await EvaluateAsync(BuildScrollScript(vertical, i, options));
                }
                await onPage(await CaptureAsync());
            }
        }

        private void EnsureInitialized()
        {
            if (_core == null)
            {
                throw new InvalidOperationException("WebView2 の準備(InitializeAsync)が済んでいません");
            }
        }

        /// <summary>
        /// 本に入っている書体(@font-face)の読み込みを待つ。使われた時点で読み込みが始まるので、書式を当ててから待つ。
        /// 本のスクリプトを止めている(IsScriptEnabled=false)と、ページの中のタイマーやPromiseの続きも動かないので、
        /// ページの中では待たずにこちらから状態を見に行く
        /// </summary>
        private async Task WaitForFontsAsync(CancellationToken token)
        {
            int waited = 0;
            while (waited < _fontTimeoutMs)
            {
                JToken status = await EvaluateAsync("document.fonts ? document.fonts.status : 'loaded'");
                if ((string)status != "loading")
                {
                    return;
                }
                await Task.Delay(_pollIntervalMs, token);
                waited += _pollIntervalMs;
            }
        }

        private Task SetViewportAsync(int width, int height)
        {
            return CallAsync("Emulation.setDeviceMetricsOverride", new { width, height, deviceScaleFactor = 1, mobile = false });
        }

        private async Task<byte[]> CaptureAsync()
        {
            string json = await CallAsync("Page.captureScreenshot", new { format = "png", fromSurface = true });
            string data = (string)JObject.Parse(json)["data"];
            if (string.IsNullOrEmpty(data))
            {
                throw new RenderException("ページの撮影に失敗しました");
            }
            return Convert.FromBase64String(data);
        }

        private async Task<JToken> EvaluateAsync(string expression)
        {
            string json = await CallAsync("Runtime.evaluate", new { expression, returnByValue = true });
            JObject response = JObject.Parse(json);
            JToken exception = response["exceptionDetails"];
            if (exception != null)
            {
                string message = (string)exception["exception"]?["description"] ?? (string)exception["text"] ?? "不明なエラー";
                throw new RenderException("ページの組版に失敗しました(" + message + ")");
            }
            return response["result"]?["value"];
        }

        private async Task<string> CallAsync(string method, object parameters)
        {
            try
            {
                return await _core.CallDevToolsProtocolMethodAsync(method, JsonConvert.SerializeObject(parameters));
            }
            catch (COMException ex)
            {
                throw new RenderException("ページの描画に失敗しました(" + method + ": " + ex.Message + ")", ex);
            }
        }

        private async Task NavigateAsync(string url, CancellationToken token)
        {
            var completion = new TaskCompletionSource<bool>();
            EventHandler<CoreWebView2NavigationCompletedEventArgs> handler = null;
            handler = (sender, e) =>
            {
                _core.NavigationCompleted -= handler;
                if (e.IsSuccess)
                {
                    completion.TrySetResult(true);
                }
                else
                {
                    completion.TrySetException(new RenderException("ページを開けません(" + url + ": " + e.WebErrorStatus + ")"));
                }
            };
            _core.NavigationCompleted += handler;
            _core.Navigate(url);

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task delay = Task.Delay(_navigationTimeoutMs, timeout.Token);
                Task finished = await Task.WhenAny(completion.Task, delay);
                timeout.Cancel();
                if (finished != completion.Task)
                {
                    _core.NavigationCompleted -= handler;
                    token.ThrowIfCancellationRequested();
                    throw new RenderException("ページの読み込みが終わりません(" + url + ")");
                }
            }
            await completion.Task;
        }

        // cssExpression はJavaScriptの式(文字列リテラルか変数名)
        private static string AddStyleScript(string cssExpression)
        {
            return "var style = document.createElementNS('http://www.w3.org/1999/xhtml', 'style');"
                + "style.textContent = " + cssExpression + ";"
                + "(document.head || document.documentElement).appendChild(style);";
        }

        // 以下のスクリプトは待ち(Promise・タイマー)を使わず、その場で終わる(本のスクリプトを止めていると待ちの続きが動かないため)。
        // 書式を変えたあとの描画の反映は、撮影(Page.captureScreenshot)が新しい画面を作ってから撮るので待たなくてよい

        private static string BuildFixedScript()
        {
            return "(function () {"
                + AddStyleScript(JsonConvert.SerializeObject("html, body { overflow: hidden !important; }"))
                + "return true; })()";
        }

        /// <summary>
        /// 本文を段組みにする。段の幅=ページの中身の幅、段の間=左右の余白2つ分なので、
        /// 横書きなら「ページの幅」、縦書きなら「ページの高さ」ずつずらすと次のページがぴったり画面に入る
        /// </summary>
        private static string BuildPaginateStyleScript(RenderOptions options)
        {
            int width = options.PageWidth;
            int height = options.PageHeight;
            int margin = options.Margin;
            int innerWidth = width - 2 * margin;
            int innerHeight = height - 2 * margin;
            string common = string.Format(CultureInfo.InvariantCulture,
                "html {{ margin: 0 !important; padding: 0 !important; width: {0}px !important; height: {1}px !important;"
                + " min-width: 0 !important; min-height: 0 !important; max-width: none !important; max-height: none !important;"
                + " overflow: hidden !important; font-size: {2}px !important; background-color: #fff !important; }}"
                + " body {{ margin: 0 !important; box-sizing: border-box !important; width: {0}px !important; height: {1}px !important;"
                + " min-width: 0 !important; min-height: 0 !important; max-width: none !important; max-height: none !important;"
                + " padding: {3}px !important; column-gap: {4}px !important; column-count: auto !important; column-fill: auto !important;"
                + " overflow: visible !important; transform: none !important; }}"
                + " img, svg, video {{ max-width: {5}px !important; max-height: {6}px !important; object-fit: contain; break-inside: avoid; }}"
                // ブラウザの既定(段落の最初と最後を1行だけ取り残さない=2行)だと、日本語の本ではページの終わりに数行の空きができる
                + " * {{ orphans: 1 !important; widows: 1 !important; }}",
                width, height, options.FontSize, margin, 2 * margin, innerWidth, innerHeight);
            string horizontal = common + string.Format(CultureInfo.InvariantCulture, " body {{ column-width: {0}px !important; }}", innerWidth);
            string vertical = common + string.Format(CultureInfo.InvariantCulture, " body {{ column-width: {0}px !important; }}", innerHeight);

            return "(function () {"
                + _isVerticalScript
                + "var css = vertical ? " + JsonConvert.SerializeObject(vertical) + " : " + JsonConvert.SerializeObject(horizontal) + ";"
                + AddStyleScript("css")
                + "return vertical; })()";
        }

        private const string _isVerticalScript =
            "var vertical = /^(vertical|sideways)/.test(getComputedStyle(document.body || document.documentElement).writingMode);";

        // 段組みの全体の長さから、何ページになるかを数える(読むとその場で組版される)
        private static string BuildCountPagesScript(RenderOptions options)
        {
            return "(function () {"
                + _isVerticalScript
                + "var scroller = document.scrollingElement || document.documentElement;"
                + "scroller.scrollLeft = 0; scroller.scrollTop = 0;"
                + string.Format(CultureInfo.InvariantCulture,
                    "var size = vertical ? scroller.scrollHeight : scroller.scrollWidth; var step = vertical ? {1} : {0};",
                    options.PageWidth, options.PageHeight)
                + "return { pages: Math.max(1, Math.ceil((size - 1) / step)), vertical: vertical }; })()";
        }

        private static string BuildScrollScript(bool vertical, int pageIndex, RenderOptions options)
        {
            string assign = vertical
                ? string.Format(CultureInfo.InvariantCulture, "scroller.scrollTop = {0};", (long)pageIndex * options.PageHeight)
                : string.Format(CultureInfo.InvariantCulture, "scroller.scrollLeft = {0};", (long)pageIndex * options.PageWidth);
            return "(function () {"
                + "var scroller = document.scrollingElement || document.documentElement;"
                + assign
                + "return true; })()";
        }
    }
}
