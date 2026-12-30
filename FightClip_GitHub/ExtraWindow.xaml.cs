using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace FightClip;

/// <summary>アプリに埋め込んだページ（Extraフォルダー）を表示する窓。ネットには接続しない。</summary>
public partial class ExtraWindow : Window
{
    // 記録はこのアドレスにひも付いて保存される。変えると、それまでの記録が見えなくなる。
    private const string Origin = "https://extra.fightclip.invalid/";

    private static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FightClip", "Extra");

    private bool closed;

    public ExtraWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await OpenAsync();
        Closed += (_, _) => { closed = true; View.Dispose(); };
    }

    private async Task OpenAsync()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, DataFolder);
            if (closed) return;
            await View.EnsureCoreWebView2Async(environment);
            if (closed) return;

            CoreWebView2 web = View.CoreWebView2;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreBrowserAcceleratorKeysEnabled = false;
            web.Settings.IsStatusBarEnabled = false;
            web.Settings.IsZoomControlEnabled = false;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, e) => e.Response = Respond(environment, e.Request.Uri);
            web.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin, StringComparison.Ordinal);
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.NavigationCompleted += (_, _) => View.Focus();
            web.Navigate(Origin + "index.html");
        }
        catch (Exception) when (closed)
        {
            // 準備が終わる前に閉じられただけなので、何も知らせない。
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowErrorAndClose("この画面を開くには、Microsoft Edge WebView2 ランタイムが必要です。\nほかの機能は、このまま使えます。");
        }
        catch (Exception ex)
        {
            ShowErrorAndClose("この画面を開けませんでした。\nほかの機能は、このまま使えます。\n\n" + ex.Message);
        }
    }

    /// <summary>埋め込んだファイルだけを返す。それ以外は、外へ取りに行かずに404を返す。</summary>
    private static CoreWebView2WebResourceResponse Respond(CoreWebView2Environment environment, string uri)
    {
        string? type = uri switch
        {
            Origin + "index.html" => "text/html; charset=utf-8",
            Origin + "DotGothic16-Regular.ttf" or Origin + "PressStart2P-Regular.ttf" => "font/ttf",
            _ => null
        };
        if (type == null) return environment.CreateWebResourceResponse(null, 404, "Not Found", "");

        Stream file = Application.GetResourceStream(
            new Uri("/FightClip;component/Extra/" + uri[Origin.Length..], UriKind.Relative)).Stream;
        return environment.CreateWebResourceResponse(file, 200, "OK", "Content-Type: " + type);
    }

    private void ShowErrorAndClose(string message)
    {
        MessageBox.Show(this, message, "FightClip", MessageBoxButton.OK, MessageBoxImage.Information);
        Close();
    }
}
