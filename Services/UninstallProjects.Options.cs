using System.Windows;
using System.Windows.Controls;

namespace YoloStudio.Services;

internal static partial class UninstallProjects
{
    internal const string OptionsArgument = "--uninstall-options";
    internal enum Group { Environment, Cache, Settings, Projects }
    internal sealed record Selection(Group Kind, string[] Paths, long Bytes, CleanupPlan? Projects = null);

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824d:N2} GB" :
        bytes >= 1 << 20 ? $"{bytes / 1048576d:N1} MB" : $"{Math.Ceiling(bytes / 1024d):N0} KB";

    private static long Measure(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException(T("目录包含链接，已保留。", "Kept because the directory contains links."));
        if (!attributes.HasFlag(FileAttributes.Directory)) return new FileInfo(path).Length;
        long bytes = 0;
        foreach (var child in Directory.EnumerateFileSystemEntries(path)) bytes += Measure(child, ct);
        return bytes;
    }

    internal static Selection Inspect(StudioSettings settings, Group kind, CancellationToken ct)
    {
        var paths = new List<string>();
        CleanupPlan? projects = null;
        if (kind == Group.Settings)
            paths.AddRange(StudioSettings.PreferenceFiles.Where(File.Exists));
        else if (!string.IsNullOrWhiteSpace(settings.Root) && Directory.Exists(settings.Root))
        {
            var service = new EnvironmentService(settings.Root);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Root));
            EnsureSafePath(Path.Combine(root, "deployment.lock"));
            if (kind == Group.Projects)
            {
                projects = ReadPlan(root);
                paths.AddRange(projects.Projects.Select(p => p.DirectoryPath));
                paths.AddRange(projects.LegacyRuns);
            }
            else paths.AddRange(service.CleanupTargets(kind == Group.Environment, settings.ExistingPython));
        }
        long bytes = 0;
        foreach (var path in paths)
        {
            EnsureSafePath(path);
            bytes += Measure(path, ct);
        }
        return new(kind, paths.ToArray(), bytes, projects);
    }

    internal static void Clean(StudioSettings settings, Selection[] selected)
    {
        if (selected.Length == 0) return;
        if (selected.Any(s => s.Kind != Group.Settings))
            EnsureSafePath(Path.Combine(settings.Root, "deployment.lock"));
        using var held = selected.Any(s => s.Kind != Group.Settings)
            ? File.Open(Path.Combine(settings.Root, "deployment.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
            : null;
        foreach (var item in selected)
        {
            var current = Inspect(settings, item.Kind, CancellationToken.None);
            if (!current.Paths.SequenceEqual(item.Paths, StringComparer.OrdinalIgnoreCase) || current.Bytes != item.Bytes)
                throw new IOException(T("文件已更改，请重新确认。", "Files have changed. Please review again."));
        }
        foreach (var item in selected.OrderBy(s => s.Kind == Group.Settings))
        {
            if (item.Projects is { } plan) { plan.Delete(); continue; }
            foreach (var path in item.Paths)
            {
                EnsureSafePath(path);
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                else File.Delete(path);
            }
        }
    }

    internal static int Choose(StudioSettings settings)
    {
        if (UpdateInstaller.IsApplicationRunning(Path.Combine(AppContext.BaseDirectory, "YoloHelper.exe"), System.Environment.ProcessId))
        {
            ShowAppRunning();
            return 1;
        }
        using var stop = new CancellationTokenSource();
        var dialog = new DialogWindow
        {
            Title = Title, Width = Math.Min(570, SystemParameters.WorkArea.Width), SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true
        };
        var layout = new DockPanel { Margin = new Thickness(22) };
        dialog.Content = layout;
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var summary = new TextBlock { Margin = new Thickness(0, 12, 0, 12), TextWrapping = TextWrapping.Wrap };
        footer.Children.Add(summary);
        var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal };
        footer.Children.Add(buttons);
        var cancel = new Button { IsCancel = true, Content = T("取消", "Cancel") };
        var submit = new Button { Margin = new Thickness(8, 0, 0, 0) };
        submit.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        buttons.Children.Add(cancel);
        buttons.Children.Add(submit);
        var body = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        void Hint(string text)
        {
            var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 8) };
            line.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
            body.Children.Add(line);
        }
        Hint(T("默认仅卸载程序。勾选下列内容才会永久删除。", "Only the app is removed by default. Checked items will be permanently deleted."));
        Hint(settings.Root);
        var names = new[] { T("内置 Python 环境", "Managed Python environments"),
            T("自动下载缓存和未完成的下载", "Download cache and partial downloads"),
            T("软件设置和个人偏好", "Settings and preferences"), T("项目、标注、训练模型和报告", "Projects, labels, models and reports") };
        var rows = names.Select(name => new CheckBox { Content = name + "  …", IsEnabled = false,
            Margin = new Thickness(0, 7, 0, 7) }).ToArray();
        var selected = new List<Selection>();
        void Refresh()
        {
            summary.Text = T($"预计额外释放 {Size(selected.Sum(x => x.Bytes))}（不含程序）",
                $"Estimated additional space: {Size(selected.Sum(x => x.Bytes))} (excluding app)");
            submit.Content = selected.Count == 0 ? T("仅卸载程序", "Remove app only") : T("继续卸载", "Continue");
        }
        foreach (var row in rows)
        {
            body.Children.Add(row);
            row.Click += (_, _) =>
            {
                if (row.Tag is not Selection item) return;
                if (row.IsChecked == true) selected.Add(item);
                else selected.Remove(item);
                Refresh();
            };
        }
        Hint(T("保留外部 Python、手动放入的安装包和其他工作目录。云端任务不会停止，请到平台核对费用。",
            "External Python, manual wheel files and other workspaces are kept. Cloud jobs keep running. Check billing with your provider."));
        Refresh();
        var token = stop.Token;
        dialog.Loaded += async (_, _) =>
        {
            foreach (var kind in new[] { Group.Settings, Group.Cache, Group.Environment, Group.Projects })
            {
                if (token.IsCancellationRequested) return;
                int i = (int)kind;
                var row = rows[i];
                try
                {
                    var item = await Task.Run(() => Inspect(settings, kind, token), token);
                    if (token.IsCancellationRequested) return;
                    row.Tag = item;
                    row.IsEnabled = item.Paths.Length != 0;
                    row.Content = names[i] + "  ·  " + Size(item.Bytes);
                    row.ToolTip = string.Join("\n", item.Paths.Take(8));
                }
                catch (OperationCanceledException) { return; }
                catch (Exception error)
                {
                    row.Content = names[i] + T("  ·  无法安全清理", "  ·  Kept for safety");
                    row.ToolTip = error.Message;
                    ToolTipService.SetShowOnDisabled(row, true);
                }
            }
        };
        bool busy = false;
        dialog.Closing += (_, e) => { if (busy) e.Cancel = true; };
        int result = 2;
        submit.Click += async (_, _) =>
        {
            var items = selected.ToArray();
            if (items.Length > 0)
            {
                var text = string.Join("\n", items.Select(x => names[(int)x.Kind] + "  ·  " + Size(x.Bytes)
                    + (x.Projects is { } p ? T($"（{p.Projects.Count} 个项目，{p.LegacyRuns.Count} 条旧版记录）",
                        $" ({p.Projects.Count} projects, {p.LegacyRuns.Count} legacy runs)") : "")));
                if (!MessageDialog.Confirm(dialog, Title, T($"将永久删除以下内容，无法撤销。请先备份重要数据。\n{settings.Root}\n\n{text}",
                    $"These items will be permanently deleted. Back up important files first.\n{settings.Root}\n\n{text}"),
                    T("永久删除并卸载", "Delete and uninstall"))) return;
            }
            busy = true;
            stop.Cancel();
            body.IsEnabled = buttons.IsEnabled = false;
            summary.Text = T("正在清理，请稍候…", "Cleaning up…");
            try { await Task.Run(() => Clean(settings, items)); result = 0; }
            catch (Exception error)
            {
                result = 1;
                MessageDialog.ShowNotice(dialog, Title, T("清理未完成，已停止卸载。部分文件可能已删除。\n",
                    "Cleanup stopped. Some files may have been removed.\n") + error.Message, true);
            }
            busy = false;
            dialog.Close();
        };
        dialog.ShowDialog();
        stop.Cancel();
        return result;
    }
}
