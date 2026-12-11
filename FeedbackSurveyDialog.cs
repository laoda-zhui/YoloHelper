using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace YoloStudio;

internal sealed class FeedbackSurveyDialog : DialogWindow
{
    private static readonly Uri Survey = new("https://wj.qq.com/s2/29033510/x1u9/");
    private static readonly Uri RuntimeDownload = new("https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download");
    private readonly WebView2 browser = new();
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button installRuntime = new()
    {
        Content = T("安装 WebView2", "Install WebView2"), Visibility = Visibility.Collapsed,
        Margin = new Thickness(0, 0, 8, 0),
    };
    private readonly CancellationTokenSource lifetime = new();

    public FeedbackSurveyDialog(int feedbackType, string? draft)
    {
        Title = T("YoloHelper 反馈问卷", "YoloHelper feedback form");
        Width = Math.Min(800, SystemParameters.WorkArea.Width);
        Height = Math.Min(740, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(435, Width);
        MinHeight = Math.Min(340, Height);
        ResizeMode = ResizeMode.CanResize;

        var layout = new DockPanel { Margin = new Thickness(16) };
        Content = layout;
        status.SetResourceReference(StyleProperty, "Hint");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.Text = T("正在打开腾讯问卷…", "Opening the Tencent form…");
        status.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(status, Dock.Top);
        layout.Children.Add(status);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var external = new Button { Content = T("在浏览器打开", "Open in browser"), Margin = new Thickness(0, 0, 8, 0) };
        var close = new Button { Content = T("返回", "Back"), IsCancel = true };
        installRuntime.Click += (_, _) => OpenBrowser(RuntimeDownload);
        external.Click += (_, _) => OpenBrowser(Survey);
        buttons.Children.Add(installRuntime);
        buttons.Children.Add(external);
        buttons.Children.Add(close);
        layout.Children.Add(buttons);
        AutomationProperties.SetName(browser, T("腾讯问卷", "Tencent questionnaire"));
        layout.Children.Add(browser);

        var token = lifetime.Token;
        Loaded += async (_, _) => await OpenSurveyAsync(feedbackType, draft, token);
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            browser.Dispose();
            lifetime.Dispose();
        };
    }

    private async Task OpenSurveyAsync(int feedbackType, string? draft, CancellationToken ct)
    {
        try
        {
            browser.CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "YoloHelper", "FeedbackWebView"),
            };
            var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await browser.EnsureCoreWebView2Async().WaitAsync(TimeSpan.FromSeconds(20), ct);
            var view = browser.CoreWebView2;
            view.Settings.AreHostObjectsAllowed = false;
            view.Settings.IsWebMessageEnabled = false;
            view.NavigationStarting += (_, args) =>
            {
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var address) && IsHttps(address))
                {
                    if (address.Host == Survey.Host) return;
                    if (args.IsUserInitiated && !args.IsRedirected) OpenBrowser(address);
                }
                args.Cancel = true;
            };
            view.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (args.IsUserInitiated && Uri.TryCreate(args.Uri, UriKind.Absolute, out var address) && IsHttps(address))
                    OpenBrowser(address);
            };
            view.NavigationCompleted += (_, args) => navigation.TrySetResult(args.IsSuccess);
            view.Navigate(Survey.AbsoluteUri);
            if (!await navigation.Task.WaitAsync(TimeSpan.FromSeconds(20), ct))
            {
                ShowLoadFailure();
                return;
            }

            var prepared = draft is null || await PrefillAsync(view, feedbackType, draft, ct);
            status.Text = prepared
                ? T("请在下方核对或填写内容，然后在问卷中点击「提交」。", "Review or fill in the form below, then select Submit in the questionnaire.")
                : T("草稿未能自动填入。可以直接填写，或返回复制草稿。", "The draft could not be filled in. Enter your feedback here or go back to copy the draft.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or FileNotFoundException)
        {
            if (ct.IsCancellationRequested) return;
            status.Text = T("缺少 WebView2 运行时。可以安装后重开问卷，或先在浏览器填写。",
                "The WebView2 Runtime is missing. Install it and reopen the form, or use your browser.");
            installRuntime.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or IOException or
            UnauthorizedAccessException or TimeoutException)
        {
            if (!ct.IsCancellationRequested) ShowLoadFailure();
        }
    }

    private static async Task<bool> PrefillAsync(CoreWebView2 view, int feedbackType, string draft, CancellationToken ct)
    {
        var script = BuildPrefillScript(feedbackType, draft);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            while (true)
            {
                var result = await view.ExecuteScriptAsync(script).WaitAsync(timeout.Token);
                if (result == "true") return true;
                if (result != "false") return false;
                await Task.Delay(230, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    private static string BuildPrefillScript(int feedbackType, string draft) => $$"""
        (() => {
            if (location.origin !== 'https://wj.qq.com' || location.pathname.replace(/\/$/, '') !== '/s2/29033510/x1u9') return null;
            // shortcut: field IDs belong to this published form. If the questions are rebuilt, update the IDs.
            const field = document.querySelector("section[data-question-id='q-6080-siYS'] textarea");
            const option = document.getElementById({{JsonSerializer.Serialize(feedbackType == 1 ? "q-8266-kDO8-o-2-k1l2" : "q-8266-kDO8-o-1-i9j0")}});
            if (!field || !option) return false;
            if (field.value) return true;
            if (!document.querySelector("section[data-question-id='q-8266-kDO8'] input:checked")) option.click();
            Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(field, {{JsonSerializer.Serialize(draft)}});
            field.dispatchEvent(new Event('input', { bubbles: true }));
            return true;
        })()
        """;

    private static bool IsHttps(Uri address) => address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0;

    private void ShowLoadFailure() => status.Text = T("无法加载问卷。可返回重试，或在浏览器中填写。",
        "Could not load the form. Go back to try again or open it in your browser.");

    private void OpenBrowser(Uri address)
    {
        try { using var process = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            status.Text = T("无法打开浏览器。", "Could not open your browser.");
        }
    }
}
