using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 公共数据清单：上面一行概况和操作（新增、修改、删除、补齐未登记的），左边清单（键、显示名、形态、值类型、默认值、保持、
/// 恢复时复位、使用数、状态，有问题的行标色），右边“使用它的节点”（双击跳到画布上的节点）。可搜索、按状态筛选。
/// </summary>
public sealed class WorkflowPublicDataPage : DockPanel
{
    private readonly DataGrid _list = Ui.Table(
        ("键", nameof(Row.Key), "1.2*"), ("显示名", nameof(Row.DisplayName), "*"), ("形态", nameof(Row.Kind), "auto"),
        ("值类型", nameof(Row.ValueType), "auto"), ("默认值", nameof(Row.Default), "0.8*"), ("保持", nameof(Row.Persistent), "auto"),
        ("恢复时复位", nameof(Row.Reset), "auto"), ("使用", nameof(Row.Uses), "auto"), ("状态", nameof(Row.Status), "*"));
    private readonly DataGrid _uses = Ui.Table(("节点", nameof(UseRow.Node), "*"), ("所在画布", nameof(UseRow.Canvas), "*"), ("用作", nameof(UseRow.Usage), "auto"));
    private readonly TextBlock _summary = Ui.Text();
    private readonly TextBox _search = Ui.Search("搜索键、显示名", 220);
    private readonly ListBox _filter = new() { SelectedIndex = 0 };
    private readonly Button _add = Ui.Button("新增", "plus");
    private readonly Button _edit = Ui.Button("修改", "edit");
    private readonly Button _remove = Ui.Button("删除", "delete");
    private readonly Button _declareMissing = Ui.Primary("补齐未登记的", "check");
    private readonly Card _usesCard;
    private WorkflowPublicDataManifestModel? _model;

    /// <summary>创建页面。</summary>
    public WorkflowPublicDataPage()
    {
        _filter.Styled("Modern.Segmented");
        foreach (var text in new[] { "全部", "有问题", "未登记", "未使用" }) _filter.Items.Add(text);
        _filter.SelectedIndex = 0;
        _search.Margin = new Thickness(12, 0, 0, 0);
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(Ui.Row(8, _add, _edit, _remove, _declareMissing).Dock(Dock.Right));
        bar.Children.Add(Ui.Row(12, _summary, _filter, _search));
        Children.Add(bar.Dock(Dock.Top));
        _usesCard = Ui.Card("使用它的节点", _uses);
        _uses.ToolTip = "双击跳到节点";
        _usesCard.Width = 380;
        _usesCard.Margin = new Thickness(10, 0, 0, 0);
        Children.Add(_usesCard.Dock(Dock.Right));
        Children.Add(Ui.Card(null, _list, padding: new Thickness(0)));
        var style = new Style(typeof(DataGridRow), (Style?)TryFindResource(typeof(DataGridRow)));
        style.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding(nameof(Row.Detail))));
        _list.RowStyle = style;
        _list.LoadingRow += (_, e) =>
        {
            if (e.Row.Item is Row row) e.Row.SetResourceReference(Control.ForegroundProperty, WorkflowTones.Fore(row.Tone) == ModernKeys.TextMuted && row.Tone == WorkflowTone.Neutral ? ModernKeys.Text : WorkflowTones.Fore(row.Tone));
        };
        _list.SelectionChanged += (_, _) => { ShowUses(); UpdateCommands(); };
        _list.MouseDoubleClick += (_, e) => { if (SelectedRow is not null) EditSelected(); };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { RemoveSelected(); e.Handled = true; }
            else if (e.Key == Key.Enter) { EditSelected(); e.Handled = true; }
        };
        _uses.MouseDoubleClick += (_, _) => { if (_uses.SelectedItem is UseRow use) UseActivated?.Invoke(this, use.Use); };
        _add.Click += (_, _) => AddNew();
        _edit.Click += (_, _) => EditSelected();
        _remove.Click += (_, _) => RemoveSelected();
        _declareMissing.Click += (_, _) => Guarded(() => _model?.DeclareMissing());
        _search.TextChanged += (_, _) => Rebuild();
        _filter.SelectionChanged += (_, _) => Rebuild();
        Unloaded += (_, _) => { if (_model is not null) _model.Changed -= OnModelChanged; };
        Loaded += (_, _) => { if (_model is not null) { _model.Changed -= OnModelChanged; _model.Changed += OnModelChanged; } Rebuild(); };
        Rebuild();
    }

    /// <summary>公共数据模型。</summary>
    public WorkflowPublicDataManifestModel? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value)) return;
            if (_model is not null) _model.Changed -= OnModelChanged;
            _model = value;
            if (_model is not null) _model.Changed += OnModelChanged;
            Rebuild();
        }
    }

    /// <summary>双击“使用它的节点”一行时发生。</summary>
    public event EventHandler<WorkflowPublicDataUse>? UseActivated;

    /// <summary>保存失败时发生。</summary>
    public event EventHandler<string>? EditError;

    private void OnModelChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) Rebuild();
        else Dispatcher.BeginInvoke(new Action(Rebuild));
    }

    private WorkflowPublicDataRow? SelectedRow => (_list.SelectedItem as Row)?.Source;

    private void Rebuild()
    {
        var selectedKey = SelectedRow?.Key;
        var rows = _model?.Rows ?? Array.Empty<WorkflowPublicDataRow>();
        var search = _search.Text.Trim();
        var filter = _filter.SelectedIndex;
        var shown = rows.Where(row =>
                (search.Length == 0 || row.Key.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                    || (row.Declaration.DisplayName?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0)
                && filter switch
                {
                    1 => row.HasError || row.Diagnostics.Count > 0,
                    2 => !row.Declared,
                    3 => row.Unused,
                    _ => true
                })
            .Select(row => new Row(row)).ToArray();
        _list.ItemsSource = shown;
        _list.SelectedItem = shown.FirstOrDefault(row => row.Key == selectedKey);
        var declared = rows.Count(row => row.Declared);
        var undeclared = rows.Count - declared;
        _summary.Text = _model is null ? "未打开流程" : $"已登记 {declared} 项" + (undeclared > 0 ? $"，{undeclared} 项节点在用但未登记" : string.Empty);
        _summary.Fore(undeclared > 0 ? ModernKeys.Warning : ModernKeys.Text);
        ShowUses();
        UpdateCommands();
    }

    private void ShowUses()
    {
        var row = SelectedRow;
        _usesCard.Subtitle = row is null ? null : $"{row.Key} · {row.Uses.Count} 处";
        _uses.ItemsSource = (row?.Uses ?? Array.Empty<WorkflowPublicDataUse>()).Select(use =>
        {
            var parts = WorkflowNoticeLocation.Split(use.PlanPath);
            return new UseRow(use, use.NodeId, parts.Count == 0 ? "主流程" : string.Join(" / ", parts), use.Declaration.Describe());
        }).ToArray();
    }

    private void UpdateCommands()
    {
        var row = SelectedRow;
        _add.IsEnabled = _model is not null;
        _edit.IsEnabled = row is not null;
        _edit.Content = row is { Declared: false } ? "登记" : "修改";
        _remove.IsEnabled = row?.Declared == true;
        _declareMissing.IsEnabled = _model?.UndeclaredCount > 0;
    }

    private void AddNew()
    {
        if (_model is null) return;
        if (WorkflowPublicDataDialog.Ask(this, _model, null, null) is { } result) Guarded(() => _model.Save(result));
    }

    private void EditSelected()
    {
        if (_model is null || SelectedRow is not { } row) return;
        var originalKey = row.Declared ? row.Key : null;
        if (WorkflowPublicDataDialog.Ask(this, _model, row.Declaration, originalKey) is { } result) Guarded(() => _model.Save(result, originalKey));
    }

    private void RemoveSelected()
    {
        if (_model is null || SelectedRow is not { Declared: true } row) return;
        var hint = row.Uses.Count > 0 ? $"仍有 {row.Uses.Count} 个节点在用 {row.Key}，删除后会显示为未登记。" : $"删除登记 {row.Key}？";
        if (!WorkflowMessage.Confirm(this, hint, "删除公共数据", "删除", danger: true)) return;
        Guarded(() => _model.Remove(row.Key));
    }

    private void Guarded(Action action)
    {
        try { action(); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException) { EditError?.Invoke(this, exception.Message); }
    }

    internal static string KindText(WorkflowPublicDataKind kind) => kind switch
    {
        WorkflowPublicDataKind.Signal => "bool 信号",
        WorkflowPublicDataKind.Value => "数值",
        _ => "队列"
    };

    private sealed class Row(WorkflowPublicDataRow source)
    {
        public WorkflowPublicDataRow Source { get; } = source;
        public string Key => Source.Key;
        public string DisplayName => Source.Declaration.DisplayName ?? string.Empty;
        public string Kind => KindText(Source.Declaration.Kind);
        public string ValueType => Source.Declaration.Kind == WorkflowPublicDataKind.Signal ? string.Empty : Source.Declaration.ValueType.ToString();
        public string Default => Source.Declaration.DefaultValueText ?? string.Empty;
        public string Persistent => Source.Declaration.Persistent ? "是" : string.Empty;
        public string Reset => Source.Declaration.ResetOnRecovery ? "是" : string.Empty;
        public string Uses => Source.Uses.Count.ToString(CultureInfo.InvariantCulture);
        public string Status => Source.Diagnostics.Count > 0 ? Source.StatusText + "：" + Source.Diagnostics[0].Message : Source.StatusText;
        public string? Detail => Source.Diagnostics.Count == 0 ? null : string.Join(Environment.NewLine, Source.Diagnostics.Select(item => item.Message));
        public WorkflowTone Tone => Source.HasError ? WorkflowTone.Error
            : !Source.Declared || Source.Diagnostics.Count > 0 ? WorkflowTone.Warning
            : Source.Unused ? WorkflowTone.Neutral : WorkflowTone.Neutral;
    }

    private sealed record UseRow(WorkflowPublicDataUse Use, string Node, string Canvas, string Usage);
}

/// <summary>公共数据窗口（画布工作区“公共数据”按钮打开，非模态）。</summary>
internal sealed class WorkflowPublicDataWindow : ModernWindow
{
    public WorkflowPublicDataWindow(DependencyObject? owner, WorkflowPublicDataPage page)
    {
        Title = "公共数据";
        Width = 1120;
        Height = 600;
        MinWidth = 760;
        MinHeight = 380;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = Ui.WindowOf(owner);
        if (Owner is null) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        page.Margin = new Thickness(14);
        Content = page;
    }
}

/// <summary>新增 / 登记 / 修改一项公共数据的对话框；保存前用模型检查，问题写在对话框里。</summary>
internal static class WorkflowPublicDataDialog
{
    public static WorkflowPublicDataDeclaration? Ask(DependencyObject owner, WorkflowPublicDataManifestModel model, WorkflowPublicDataDeclaration? initial, string? originalKey)
    {
        var key = new TextBox();
        var displayName = new TextBox();
        var kind = new ComboBox { ItemsSource = new[] { WorkflowPublicDataKind.Signal, WorkflowPublicDataKind.Value, WorkflowPublicDataKind.Queue } };
        kind.ItemTemplate = TextTemplate(value => WorkflowPublicDataPage.KindText((WorkflowPublicDataKind)value));
        var valueType = new ComboBox { ItemsSource = Enum.GetValues(typeof(E_SignalValueType)).Cast<E_SignalValueType>().ToArray() };
        var defaultValue = new TextBox();
        var persistent = new CheckBox { Content = "保持（断电保存）" };
        var reset = new CheckBox { Content = "故障恢复放行时复位为默认值（交接握手信号用）" };
        var error = new InfoBar { Kind = StatusKind.Error, Margin = new Thickness(0, 8, 0, 0) };
        var value = initial ?? WorkflowPublicDataDeclaration.Signal(string.Empty);
        key.Text = value.Key;
        displayName.Text = value.DisplayName ?? string.Empty;
        kind.SelectedItem = value.Kind;
        valueType.SelectedItem = value.ValueType;
        defaultValue.Text = value.DefaultValueText ?? string.Empty;
        persistent.IsChecked = value.Persistent;
        reset.IsChecked = value.ResetOnRecovery;
        void SyncKind()
        {
            var signal = kind.SelectedItem is WorkflowPublicDataKind.Signal;
            if (signal) valueType.SelectedItem = E_SignalValueType.Boolean;
            valueType.IsEnabled = !signal;
            defaultValue.IsEnabled = kind.SelectedItem is not WorkflowPublicDataKind.Queue;
        }
        kind.SelectionChanged += (_, _) => SyncKind();
        SyncKind();
        var body = new StackPanel();
        FormField.SetLabelWidth(body, 90);
        body.Children.Add(new FormField { Label = "键", Content = key, Description = "节点里引用的名字，流程内唯一。" });
        body.Children.Add(new FormField { Label = "显示名", Content = displayName });
        body.Children.Add(new FormField { Label = "形态", Content = kind });
        body.Children.Add(new FormField { Label = "值类型", Content = valueType });
        body.Children.Add(new FormField { Label = "默认值", Content = defaultValue });
        body.Children.Add(new FormField { Label = " ", Content = persistent });
        body.Children.Add(new FormField { Label = " ", Content = reset });
        body.Children.Add(error);
        var title = originalKey is null ? (initial is null ? "新增公共数据" : "登记公共数据") : "修改公共数据";
        var dialog = new WorkflowDialogWindow(owner, title, body, 520, double.NaN);
        WorkflowPublicDataDeclaration? result = null;
        dialog.Validate = () =>
        {
            var declaration = new WorkflowPublicDataDeclaration(
                key.Text.Trim(),
                (WorkflowPublicDataKind)kind.SelectedItem!,
                (E_SignalValueType)valueType.SelectedItem!,
                defaultValue.IsEnabled && !string.IsNullOrWhiteSpace(defaultValue.Text) ? defaultValue.Text.Trim() : null,
                persistent.IsChecked == true,
                string.IsNullOrWhiteSpace(displayName.Text) ? null : displayName.Text.Trim(),
                reset.IsChecked == true);
            if (model.Check(declaration, originalKey) is { } problem)
            {
                error.Message = problem;
                return false;
            }
            result = declaration;
            return true;
        };
        dialog.Loaded += (_, _) => { key.Focus(); key.SelectAll(); };
        return dialog.ShowDialog() == true ? result : null;
    }

    private static DataTemplate TextTemplate(Func<object, string> text)
    {
        var factory = new FrameworkElementFactory(typeof(TextBlock));
        factory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = new FuncConverter(text) });
        return new DataTemplate { VisualTree = factory };
    }

    private sealed class FuncConverter(Func<object, string> convert) : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is null ? string.Empty : convert(value);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
