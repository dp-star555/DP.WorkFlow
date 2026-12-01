using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DP.WorkFlow.Persistence.Json;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>发布确认框：上面是这次发布改了什么，下面填发布说明。流程库页和设计页共用。</summary>
public sealed class WorkflowPublishWindow : ModernWindow
{
    private readonly TextBox _note = new() { MaxLength = 200 };

    private WorkflowPublishWindow(string name, string changes)
    {
        Title = $"发布 · {name}";
        Width = 620;
        Height = 440;
        MinWidth = 420;
        MinHeight = 320;
        ShowInTaskbar = false;
        ShowMinimize = false;
        ShowMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Modern.SetPlaceholder(_note, "这次改了什么");
        var changesBox = new TextBox
        {
            Text = changes,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        changesBox.Styled("Modern.CodeBox");
        var hint = Ui.Muted("发布后替换正式流程文件，记一个版本，没有流程在运行时重新加载。", wrap: true);
        hint.Margin = new Thickness(0, 0, 0, 8);
        var noteLabel = Ui.Text("发布说明（记进版本历史）：");
        noteLabel.Margin = new Thickness(0, 10, 0, 4);
        var body = new DockPanel { Margin = new Thickness(16, 12, 16, 4) };
        body.Children.Add(hint.Dock(Dock.Top));
        body.Children.Add(_note.Dock(Dock.Bottom));
        body.Children.Add(noteLabel.Dock(Dock.Bottom));
        body.Children.Add(changesBox);
        Content = body;
        var ok = Ui.Primary("发布", "upload", () => DialogResult = true);
        ok.IsDefault = true;
        var cancel = Ui.Button("取消", null, () => DialogResult = false);
        cancel.IsCancel = true;
        var footer = Ui.Row(8, ok, cancel);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new Thickness(16, 10, 16, 12);
        Footer = footer;
        Loaded += (_, _) => _note.Focus();
    }

    /// <summary>
    /// 走一遍发布：先检查（不过就列出原因），再确认并填说明，最后发布。
    /// </summary>
    /// <param name="owner">所属元素。</param>
    /// <param name="publisher">发布器。</param>
    /// <param name="name">库里的名字。</param>
    /// <returns>发布后的版本；取消或没通过检查时为空。</returns>
    /// <exception cref="InvalidOperationException">发布被准入拒绝或改文件出错。</exception>
    public static async Task<WorkflowLibraryVersion?> RunAsync(DependencyObject? owner, WorkflowDraftPublisher publisher, string name)
    {
        if (publisher is null) throw new ArgumentNullException(nameof(publisher));
        var issues = publisher.Check(name);
        if (issues.Count > 0)
        {
            WorkflowMessage.Error(owner, string.Join(Environment.NewLine, issues.Take(30)) + (issues.Count > 30 ? Environment.NewLine + $"……共 {issues.Count} 条" : string.Empty),
                $"{name} 不能发布");
            return null;
        }
        var window = new WorkflowPublishWindow(name, publisher.DescribeChanges(name)) { Owner = Ui.WindowOf(owner) };
        if (window.Owner is null) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (window.ShowDialog() != true)
            return null;
        return await publisher.PublishAsync(name, window._note.Text).ConfigureAwait(true);
    }

    /// <summary>版本的一行说明，例如“v3（张工）”。</summary>
    /// <param name="version">版本。</param>
    public static string Describe(WorkflowLibraryVersion version) =>
        "v" + version.Version.ToString(CultureInfo.InvariantCulture) + (version.SavedBy is { Length: > 0 } by ? $"（{by}）" : string.Empty);
}

/// <summary>只读的长文本窗口（查看修改、比较结果等），文字可选中复制。</summary>
public static class WorkflowTextWindow
{
    /// <summary>显示一段只读文字。</summary>
    /// <param name="owner">所属元素。</param>
    /// <param name="title">标题。</param>
    /// <param name="text">内容。</param>
    public static void Show(DependencyObject? owner, string title, string text)
    {
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 12, 16, 4)
        };
        box.Styled("Modern.CodeBox");
        var window = new ModernWindow
        {
            Title = title,
            Content = box,
            Width = 620,
            Height = 460,
            MinWidth = 400,
            MinHeight = 260,
            ShowInTaskbar = false,
            ShowMinimize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Ui.WindowOf(owner)
        };
        if (window.Owner is null) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var close = Ui.Primary("关闭", null, window.Close);
        close.IsCancel = true;
        close.IsDefault = true;
        var footer = Ui.Row(8, close);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new Thickness(16, 10, 16, 12);
        window.Footer = footer;
        window.ShowDialog();
    }
}
