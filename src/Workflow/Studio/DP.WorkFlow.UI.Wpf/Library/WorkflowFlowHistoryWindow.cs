using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DP.WorkFlow.Persistence.Json;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>历史版本（每次发布一版）：列出版本，和已发布的（或上一版）比较，把所选版本恢复成草稿。</summary>
internal sealed class WorkflowFlowHistoryWindow : ModernWindow
{
    private readonly WorkflowFlowLibrary _library;
    private readonly WorkflowLibraryEntry _entry;
    private readonly DataGrid _versions = Ui.Table(("版本", nameof(VersionRow.Version), "70"), ("时间", nameof(VersionRow.Time), "150"),
        ("发布人", nameof(VersionRow.By), "120"), ("说明", nameof(VersionRow.Note), "*"));
    private readonly TextBox _diff = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.NoWrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        AcceptsReturn = true,
        VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Button _compare;
    private readonly Button _comparePrevious;
    private readonly Button _restore;

    public WorkflowFlowHistoryWindow(WorkflowFlowLibrary library, WorkflowLibraryEntry entry, bool canEdit)
    {
        _library = library;
        _entry = entry;
        Title = $"历史版本 · {entry.Name}";
        Width = 820;
        Height = 560;
        MinWidth = 560;
        MinHeight = 360;
        ShowInTaskbar = false;
        ShowMinimize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _diff.Styled("Modern.CodeBox");

        _restore = Ui.Primary("恢复成草稿", "restore", Restore);
        _compare = Ui.Button("和已发布的比较", null, () => { if (Selected is { } version) ShowDiff($"v{version.Version} → 已发布", version.Version, 0); });
        _comparePrevious = Ui.Button("和上一版比较", null, () =>
        {
            if (Selected is { } version && Previous(version) is { } previous) ShowDiff($"v{previous.Version} → v{version.Version}", previous.Version, version.Version);
        });

        var rows = library.GetVersions(entry.Name).Reverse().Select(version => new VersionRow(version)).ToArray();
        _versions.ItemsSource = rows;
        var grid = Ui.Grid("*", "*,auto,auto,220");
        grid.Margin = new Thickness(16, 12, 16, 8);
        grid.Children.Add(_versions.At(0, 0));
        grid.Children.Add(Ui.Splitter(vertical: false).At(1, 0));
        var buttons = Ui.Row(8, _restore, _compare, _comparePrevious);
        buttons.Margin = new Thickness(0, 0, 0, 8);
        grid.Children.Add(buttons.At(2, 0));
        grid.Children.Add(_diff.At(3, 0));
        Content = grid;
        var close = Ui.Button("关闭", null, Close);
        close.IsCancel = true;
        var footer = Ui.Row(8, close);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Margin = new Thickness(16, 10, 16, 12);
        Footer = footer;

        _compare.IsEnabled = entry.IsPublished;
        _restore.IsEnabled = false;
        _comparePrevious.IsEnabled = false;
        _versions.SelectionChanged += (_, _) =>
        {
            _comparePrevious.IsEnabled = Previous(Selected) is not null;
            _compare.IsEnabled = entry.IsPublished && Selected is not null;
            _restore.IsEnabled = canEdit && Selected is not null;
        };
        _diff.Text = rows.Length == 0 ? "还没有历史版本。每次发布会记一版。" : "选一个版本，再点“和已发布的比较”或“和上一版比较”。";
    }

    /// <summary>恢复到的版本；没恢复时为空。</summary>
    public int? Restored { get; private set; }

    private WorkflowLibraryVersion? Selected => (_versions.SelectedItem as VersionRow)?.Source;

    private WorkflowLibraryVersion? Previous(WorkflowLibraryVersion? version) =>
        version is null ? null : _library.GetVersions(_entry.Name).LastOrDefault(item => item.Version < version.Version);

    private void ShowDiff(string title, int older, int newer)
    {
        try
        {
            var diff = WorkflowFlowLibrary.Compare(_library.ReadContent(_entry.Name, older), _library.ReadContent(_entry.Name, newer));
            _diff.Text = WorkflowFlowComparisonText.Describe(title, diff);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            _diff.Text = exception.Message;
        }
    }

    private void Restore()
    {
        if (Selected is not { } version) return;
        var replace = System.IO.File.Exists(_library.DraftPathOf(_entry.Name)) ? "现有的草稿会被替换。" : string.Empty;
        if (!WorkflowMessage.Confirm(this, $"把 v{version.Version} 恢复成 {_entry.Name} 的草稿？{replace}发布后才生效，正在跑的流程不受影响。", "恢复版本", "恢复")) return;
        try
        {
            _library.Restore(_entry.Name, version.Version);
            Restored = version.Version;
            Close();
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            _diff.Text = exception.Message;
        }
    }

    private sealed class VersionRow(WorkflowLibraryVersion source)
    {
        public WorkflowLibraryVersion Source { get; } = source;

        public string Version => "v" + Source.Version.ToString(CultureInfo.InvariantCulture);

        public string Time => Source.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        public string By => Source.SavedBy ?? string.Empty;

        public string Note => Source.Note ?? string.Empty;
    }
}
