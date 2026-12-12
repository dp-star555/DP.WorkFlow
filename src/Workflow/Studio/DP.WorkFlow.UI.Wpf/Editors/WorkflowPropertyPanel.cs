using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 节点参数面板：按分类和分组（可折叠）列出节点参数，每行“名称 | 编辑器”，底部显示选中参数的说明。
/// 排版规则：所有行同高（编辑器统一取主题控件高度），名称列宽度对所有行一致（编辑器左缘对齐），分组只缩进名称，不压缩编辑器。
/// 编辑器按参数种类生成：文本、数值（带范围和步进）、开关、枚举 / 候选下拉、文件 / 文件夹路径、
/// 工作流输入（来源图标切换固定值 / 绑定，绑定打开树形选择）、脚本、集合 / 对象、领域操作按钮。
/// 结构不变时只同步值（保留焦点和滚动位置），输入来源变化只重建那一行。
/// </summary>
public sealed class WorkflowPropertyPanel : UserControl
{
    private readonly StackPanel _content = new() { Margin = new Thickness(0, 0, 4, 0) };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _detailTitle = Ui.Bold();
    private readonly TextBlock _detailText = Ui.Caption(wrap: true);
    private readonly Border _details;
    private readonly WrapPanel _filters;
    private PropertyRow? _current;
    private readonly TextBox _search = Ui.Search("搜索参数", double.NaN);
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private readonly Dictionary<FrameworkElement, string[]> _groupAncestors = new();
    private readonly Dictionary<string, PropertyRow> _rows = new(StringComparer.Ordinal);
    private WorkflowDesignerSession? _session;
    private string? _entryNodeId;
    private WorkflowPropertyInspectorModel? _model;
    private WorkflowPropertyChoiceProvider? _choiceProvider;
    private IServiceProvider? _services;
    private Func<IWorkflowNodeModel, IReadOnlyList<WorkflowPropertyEntry>>? _additionalProperties;
    private bool _building;
    private bool _editing;
    private int _generation;
    private bool _hideScriptProperty;
    private string? _schemaKey;
    private Dictionary<string, string> _inputStates = new(StringComparer.Ordinal);

    /// <summary>创建参数面板。</summary>
    public WorkflowPropertyPanel()
    {
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _content };
        _search.Margin = new Thickness(0, 0, 0, 6);
        var detailBody = new StackPanel();
        detailBody.Children.Add(_detailTitle);
        _detailText.Margin = new Thickness(0, 3, 0, 0);
        detailBody.Children.Add(_detailText);
        _details = new Border
        {
            Child = detailBody,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(1)
        };
        _details.Back(ModernKeys.SurfaceAlt);
        _details.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        _details.SetResourceReference(Border.CornerRadiusProperty, ModernKeys.Radius);
        // 两个筛选勾选框并排一行，没有可筛的内容时整行收起。
        _filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        _filters.Children.Add(_advanced);
        _filters.Children.Add(_modifiedOnly);
        var layout = new DockPanel();
        layout.Children.Add(_search.Dock(Dock.Top));
        layout.Children.Add(_filters.Dock(Dock.Top));
        _modifiedOnly.Click += (_, _) => Rebuild(force: true);
        _advanced.IsChecked = s_showAdvanced;
        _advanced.Click += (_, _) => { s_showAdvanced = _advanced.IsChecked == true; Rebuild(force: true); };
        layout.Children.Add(_details.Dock(Dock.Bottom));
        layout.Children.Add(_scroll);
        Content = layout;
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); Rebuild(force: true); };
        _search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        Unloaded += (_, _) => _searchTimer.Stop();
        ShowDetails(null);
    }

    /// <summary>领域描述生成的附加属性；与普通属性共用提交及撤销。</summary>
    public Func<IWorkflowNodeModel, IReadOnlyList<WorkflowPropertyEntry>>? AdditionalProperties
    {
        get => _additionalProperties;
        set { _additionalProperties = value; RecreateModel(); }
    }

    /// <summary>画布会话（跟随它的单选节点）。</summary>
    public WorkflowDesignerSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            _session = value;
            RecreateModel();
        }
    }

    /// <summary>绑定分析使用的流程入口。</summary>
    public string? EntryNodeId
    {
        get => _entryNodeId;
        set
        {
            if (_entryNodeId == value) return;
            _entryNodeId = value;
            RecreateModel();
        }
    }

    /// <summary>
    /// 候选值提供者：宿主用它把机器配置（例如已发布的逻辑图像源）注入参数面板；未设置时候选编辑器退回文本输入。
    /// </summary>
    public WorkflowPropertyChoiceProvider? ChoiceProvider
    {
        get => _choiceProvider;
        set
        {
            if (ReferenceEquals(_choiceProvider, value)) return;
            _choiceProvider = value;
            RecreateModel();
        }
    }

    /// <summary>宿主交给流程的服务表；节点通过 <see cref="IWorkflowPropertyChoices"/> 用它提供下拉候选。</summary>
    public IServiceProvider? Services
    {
        get => _services;
        set
        {
            if (ReferenceEquals(_services, value)) return;
            _services = value;
            if (_model is not null) _model.Services = value;
        }
    }

    /// <summary>在专用脚本页面存在时隐藏参数表中的脚本正文。</summary>
    public bool HideScriptProperty
    {
        get => _hideScriptProperty;
        set
        {
            if (_hideScriptProperty == value) return;
            _hideScriptProperty = value;
            Rebuild(force: true);
        }
    }

    /// <summary>当前参数（测试和宿主检查用）。</summary>
    public IReadOnlyList<WorkflowPropertyEntry> Entries => _model?.Entries ?? Array.Empty<WorkflowPropertyEntry>();

    /// <summary>参数转换或绑定提交失败时发生。</summary>
    public event EventHandler<string>? EditError;

    /// <summary>请求打开由插件页面提供的独立属性编辑窗口。</summary>
    public event EventHandler<WorkflowPropertyActionRequest>? PropertyActionRequested;

    private void RecreateModel()
    {
        if (_model is not null)
        {
            _model.Changed -= OnModelChanged;
            _model.Dispose();
            _model = null;
        }
        if (_session is not null && !string.IsNullOrWhiteSpace(_entryNodeId))
        {
            _model = new WorkflowPropertyInspectorModel(_session, _entryNodeId!, _choiceProvider, _additionalProperties) { Services = _services };
            _model.Changed += OnModelChanged;
        }
        Rebuild(force: true);
    }

    private void OnModelChanged(object? sender, EventArgs e)
    {
        if (_editing) return;
        if (Dispatcher.CheckAccess()) Rebuild(force: false);
        else Dispatcher.BeginInvoke(new Action(() => Rebuild(force: false)));
    }

    // 高级参数默认隐藏；勾选“显示高级参数”或搜索时出现。勾选状态在本次程序运行内对所有参数面板保持。
    private static bool s_showAdvanced;
    private readonly CheckBox _advanced = new() { Content = "显示高级参数", Margin = new Thickness(2, 2, 16, 2), Visibility = Visibility.Collapsed };

    // “只看已修改”：只列出与新建节点取值不同的参数，便于对照调过哪些参数。
    private readonly CheckBox _modifiedOnly = new() { Content = "只看已修改", Margin = new Thickness(2, 2, 16, 2), Visibility = Visibility.Collapsed };

    private bool ShowsEntry(WorkflowPropertyEntry entry) => (!HideScriptProperty || entry.Name != nameof(IWorkflowScriptNode.Script))
        && (!entry.IsAdvanced || s_showAdvanced || _search.Text.Trim().Length > 0 || _modifiedOnly.IsChecked == true && entry.IsModified)
        && (_modifiedOnly.IsChecked != true || entry.IsModified);

    private string SchemaKey() => (_model!.SelectedNode?.Id ?? string.Empty) + "\u001d" + _search.Text.Trim() + "\u001d" + string.Join("\u001f", _model.Entries
        .Where(ShowsEntry)
        .Select(entry => string.Join("\u001e",
            entry.Name, entry.ValueType.AssemblyQualifiedName, entry.EditorKind, entry.DisplayName, entry.Category,
            string.Join("\u001a", entry.GroupPath), entry.Description, entry.EditorKey, entry.EditorFilter, entry.EditorDialogTitle,
            entry.EditorCheckExists, entry.NumberMinimum, entry.NumberMaximum, entry.IsReadOnly,
            entry.EditorKind == WorkflowPropertyEditorKind.Action ? entry.Value : null,
            entry.EditorKind == WorkflowPropertyEditorKind.Action ? entry.ActionBlockReason : null,
            string.Join("\u001c", entry.Choices.Select(choice => choice.Label + "\u001b" + choice.Value)))));

    private Dictionary<string, string> InputStates() => _model!.Entries
        .Where(entry => ShowsEntry(entry) && entry.EditorKind == WorkflowPropertyEditorKind.WorkflowInput)
        .ToDictionary(entry => entry.Name, entry => string.Join("\u001e",
            entry.GetInputSource(), entry.GetInputBinding(),
            entry.CanEditInputLiteralAsText ? entry.GetInputLiteral() : entry.GetInputLiteral() is not null), StringComparer.Ordinal);

    private void Rebuild(bool force)
    {
        if (_building) return;
        _building = true;
        try
        {
            if (_model?.SelectedNode is null)
            {
                _generation++;
                _schemaKey = null;
                _rows.Clear();
                _groupAncestors.Clear();
                _content.Children.Clear();
                _current = null;
                _filters.Visibility = Visibility.Collapsed;
                _content.Children.Add(new EmptyState { Icon = "settings", Title = "选择节点以编辑参数", Margin = new Thickness(0, 24, 0, 0) });
                ShowDetails(null);
                return;
            }
            int advanced = _model.Entries.Count(entry => entry.IsAdvanced);
            _advanced.Visibility = advanced > 0 ? Visibility.Visible : Visibility.Collapsed;
            _advanced.Content = $"显示高级参数（{advanced}）";
            _advanced.IsChecked = s_showAdvanced;
            int modified = _model.Entries.Count(entry => entry.IsModified);
            _modifiedOnly.Visibility = modified > 0 || _modifiedOnly.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            _modifiedOnly.Content = $"只看已修改（{modified}）";
            _filters.Visibility = _advanced.Visibility == Visibility.Visible || _modifiedOnly.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            var schema = SchemaKey();
            var inputs = InputStates();
            if (!force && schema == _schemaKey)
            {
                foreach (var entry in _model.Entries.Where(ShowsEntry))
                {
                    if (!_rows.TryGetValue(entry.Name, out var row)) continue;
                    var changed = inputs.TryGetValue(entry.Name, out var state) && (!_inputStates.TryGetValue(entry.Name, out var previous) || previous != state);
                    if (changed) row.ReplaceEditor(CreateEditor(entry));
                    else row.Refresh(entry);
                }
                _inputStates = inputs;
                return;
            }
            _generation++;
            _schemaKey = schema;
            _inputStates = inputs;
            var offset = _scroll.VerticalOffset;
            var current = _current?.Entry.Name;
            _content.Children.Clear();
            _rows.Clear();
            _groupAncestors.Clear();
            _current = null;
            var visible = _model.Entries.Where(ShowsEntry).Where(MatchesSearch).ToArray();
            if (visible.Length == 0)
                _content.Children.Add(new EmptyState { Icon = "search", Title = _search.Text.Trim().Length > 0 ? "没有匹配的参数" : "这个节点没有参数", Margin = new Thickness(0, 24, 0, 0) });
            foreach (var category in visible.GroupBy(entry => entry.Category, StringComparer.Ordinal))
            {
                _content.Children.Add(CreateCategory(category.Key));
                AddGroupedRows(category.Key, category.ToArray());
            }
            if (current is not null && _rows.TryGetValue(current, out var again)) Select(again);
            else ShowDetails(null);
            _scroll.ScrollToVerticalOffset(offset);
        }
        finally
        {
            _building = false;
        }
    }

    private bool Searching => _search.Text.Trim().Length > 0;

    private bool MatchesSearch(WorkflowPropertyEntry entry)
    {
        var search = _search.Text.Trim();
        return search.Length == 0
            || entry.DisplayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
            || entry.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
            || entry.Category.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
            || entry.GroupPath.Any(group => group.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
            || entry.Description.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
            || (Convert.ToString(entry.Value, CultureInfo.InvariantCulture)?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;
    }

    private FrameworkElement CreateCategory(string category)
    {
        var key = "category:" + category;
        var button = GroupButton(category, key, depth: 0);
        button.Tag = category;
        button.Click += (_, _) =>
        {
            if (Searching) return;
            if (!_collapsed.Add(key)) _collapsed.Remove(key);
            SetGroupHeader(button, key);
            foreach (var row in _groupAncestors.Keys.Where(row => Equals(row.Tag, category))) UpdateVisibility(row, category);
        };
        // 分类标题下方一条细线，和上一分类之间留空，层级一眼可分。
        var header = new Border
        {
            Child = button,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, _content.Children.Count == 0 ? 0 : 10, 0, 4),
            Tag = category
        };
        header.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        return header;
    }

    private void AddGroupedRows(string category, IReadOnlyList<WorkflowPropertyEntry> entries)
    {
        AddLevel(entries, new[] { "category:" + category }, 0);

        void AddLevel(IReadOnlyList<WorkflowPropertyEntry> current, string[] ancestors, int depth)
        {
            foreach (var entry in current.Where(entry => entry.GroupPath.Count <= depth))
            {
                var row = new PropertyRow(this, entry, CreateEditor(entry)) { Tag = category };
                _rows[entry.Name] = row;
                _content.Children.Add(row);
                _groupAncestors[row] = ancestors;
                UpdateVisibility(row, category);
            }
            foreach (var group in current.Where(entry => entry.GroupPath.Count > depth).GroupBy(entry => entry.GroupPath[depth], StringComparer.Ordinal))
            {
                var key = ancestors[ancestors.Length - 1] + ":" + group.Key.Length + ":" + group.Key;
                var button = GroupButton(group.Key, key, depth + 1);
                button.Tag = category;
                AutomationProperties.SetName(button, group.Key);
                button.Click += (_, _) =>
                {
                    if (Searching) return;
                    if (!_collapsed.Add(key)) _collapsed.Remove(key);
                    SetGroupHeader(button, key);
                    foreach (var row in _groupAncestors.Keys.Where(row => Equals(row.Tag, category))) UpdateVisibility(row, category);
                };
                _content.Children.Add(button);
                _groupAncestors[button] = ancestors;
                UpdateVisibility(button, category);
                AddLevel(group.ToArray(), ancestors.Concat(new[] { key }).ToArray(), depth + 1);
            }
        }
    }

    private void UpdateVisibility(FrameworkElement row, string category) =>
        row.Visibility = !Searching && _groupAncestors[row].Any(_collapsed.Contains) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>名称列每级分组的缩进。</summary>
    private const double IndentStep = 12;
    /// <summary>折叠箭头占的宽度（箭头 12 + 间距 6）；行名称与同级分组标题的文字左缘对齐。</summary>
    private const double ChevronWidth = 18;

    // 分类标题（depth 0）：强调色粗体；子分组：普通字重，按层级缩进。高度都是一行参数的高度。
    private Button GroupButton(string text, string key, int depth)
    {
        var chevron = new Icon { Width = 12, Height = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(Icon.ForegroundProperty, ModernKeys.TextMuted);
        var label = depth == 0 ? Ui.Bold(text) : Ui.Text(text);
        if (depth == 0) label.Fore(ModernKeys.Accent);
        else label.FontWeight = FontWeights.SemiBold;
        var button = new Button
        {
            Content = Ui.Row(0, chevron, label),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(depth == 0 ? 0 : ChevronWidth + (depth - 1) * IndentStep, 0, 4, 0),
            MinWidth = 0,
            MinHeight = 0
        };
        button.Styled("Modern.TextButton");
        button.SetResourceReference(HeightProperty, ModernKeys.ControlHeight);
        SetGroupHeader(button, key);
        return button;
    }

    private void SetGroupHeader(Button button, string key)
    {
        if (button.Content is SpacedPanel { Children.Count: > 0 } panel && panel.Children[0] is Icon chevron)
            chevron.Kind = _collapsed.Contains(key) && !Searching ? "chevronRight" : "chevronDown";
    }

    private void ShowDetails(WorkflowPropertyEntry? entry)
    {
        // 没选参数时不占位置，也不放“请选择”之类的提示字。
        _details.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        if (entry is null) return;
        _detailTitle.Text = entry.DisplayName;
        var range = entry.NumberMinimum.HasValue || entry.NumberMaximum.HasValue
            ? $"    范围：{entry.NumberMinimum?.ToString(CultureInfo.CurrentCulture) ?? "—"} ~ {entry.NumberMaximum?.ToString(CultureInfo.CurrentCulture) ?? "—"}" : string.Empty;
        _detailText.Text = (string.IsNullOrWhiteSpace(entry.Description) ? string.Empty : entry.Description + Environment.NewLine)
            + $"属性：{entry.Name}    类型：{WorkflowTypeText.Describe(entry.WorkflowInputType ?? entry.ValueType)}{range}"
            + (entry.HasDefault ? $"    默认值：{entry.DefaultText}" + (entry.IsModified ? "（已修改）" : "") : string.Empty)
            + (entry.EditorKind == WorkflowPropertyEditorKind.Action && entry.ActionBlockReason.Length > 0 ? Environment.NewLine + entry.ActionBlockReason : string.Empty);
    }

    // ===== 编辑器 =====

    private FrameworkElement CreateEditor(WorkflowPropertyEntry entry)
    {
        if (entry.EditorKind == WorkflowPropertyEditorKind.Action) return CreateActionEditor(entry);
        if (entry.EditorKind == WorkflowPropertyEditorKind.ReadOnly || entry.IsReadOnly && entry.EditorKind != WorkflowPropertyEditorKind.WorkflowInput)
            return ReadOnlyText(Convert.ToString(entry.Value, CultureInfo.CurrentCulture) ?? string.Empty);
        if (entry.EditorKind == WorkflowPropertyEditorKind.Boolean)
        {
            var check = new CheckBox { IsChecked = entry.Value is true, VerticalAlignment = VerticalAlignment.Center };
            check.Styled("Modern.Switch");
            check.Click += (_, _) => TryEdit(() => _model!.SetValue(entry, check.IsChecked == true));
            return check;
        }
        if (entry.EditorKind == WorkflowPropertyEditorKind.Enum)
        {
            var type = Nullable.GetUnderlyingType(entry.ValueType) ?? entry.ValueType;
            var combo = new ComboBox { ItemsSource = Enum.GetValues(type).Cast<object>().Distinct().ToArray(), SelectedItem = entry.Value };
            combo.SelectionChanged += (_, _) => { if (!_building && combo.SelectedItem is { } value && !Equals(value, entry.Value)) TryEdit(() => _model!.SetValue(entry, value)); };
            return combo;
        }
        if (entry.EditorKind == WorkflowPropertyEditorKind.Choice)
        {
            var combo = new ComboBox { ItemsSource = entry.Choices, DisplayMemberPath = nameof(WorkflowPropertyChoice.Label) };
            combo.SelectedItem = entry.Choices.FirstOrDefault(choice => Equals(choice.Value, entry.Value));
            combo.SelectionChanged += (_, _) =>
            {
                if (!_building && combo.SelectedItem is WorkflowPropertyChoice choice && !Equals(choice.Value, entry.Value))
                    TryEdit(() => _model!.SetValue(entry, choice.Value), rebuild: true);
            };
            return combo;
        }
        if (string.Equals(entry.EditorKey, WorkflowPropertyEditorKeys.FilePath, StringComparison.Ordinal)
            || string.Equals(entry.EditorKey, WorkflowPropertyEditorKeys.FolderPath, StringComparison.Ordinal))
            return CreatePathEditor(entry);
        if (entry.EditorKind == WorkflowPropertyEditorKind.WorkflowInput) return CreateInputEditor(entry);
        if (entry.EditorKind == WorkflowPropertyEditorKind.Script)
            return Ui.Button("打开智能脚本编辑器…", "edit", () => EditScript(entry));
        if (entry.EditorKind == WorkflowPropertyEditorKind.Structured)
            return Ui.Button("编辑集合 / 对象…", "columns", () => EditStructuredValue(entry));
        if (entry.EditorKind == WorkflowPropertyEditorKind.Number && IsNumeric(entry.ValueType)) return CreateNumberEditor(entry);
        return CreateTextEditor(entry);
    }

    private static bool IsNumeric(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(double) || t == typeof(float) || t == typeof(decimal) || t == typeof(byte);
    }

    private static bool IsInteger(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte);
    }

    private FrameworkElement CreateNumberEditor(WorkflowPropertyEntry entry)
    {
        var integer = IsInteger(entry.ValueType);
        var box = new NumberBox
        {
            Minimum = entry.NumberMinimum ?? -1_000_000_000d,
            Maximum = entry.NumberMaximum ?? 1_000_000_000d,
            Decimals = integer ? 0 : 3,
            Increment = integer ? 1 : 0.1,
            AllowEmpty = Nullable.GetUnderlyingType(entry.ValueType) is not null,
            Value = ToDouble(entry.Value),
            // 参数表每行同高：不放上下箭头（ModernUI.Wpf 的箭头按图标按钮高度叠两层，会把行撑到两倍高）。
            // 获得焦点后滚轮或 ↑↓ 键照样步进。
            ShowSpinner = false
        };
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(NumberBox.ValueProperty, typeof(NumberBox)).AddValueChanged(box, (_, _) =>
        {
            if (_building || Equals(ToDouble(entry.Value), box.Value)) return;
            var target = Nullable.GetUnderlyingType(entry.ValueType) ?? entry.ValueType;
            TryEdit(() => _model!.SetValue(entry, box.Value is { } value ? Convert.ChangeType(value, target, CultureInfo.InvariantCulture) : null));
        });
        return box;
    }

    private static double? ToDouble(object? value) => value is null ? null : Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private FrameworkElement CreateTextEditor(WorkflowPropertyEntry entry)
    {
        var text = new TextBox { Text = Convert.ToString(entry.Value, CultureInfo.InvariantCulture) ?? string.Empty };
        // 只提交用户实际改过的文字：失去焦点时，未编辑的旧显示值不能覆盖别处已更新的属性。
        var shown = text.Text;
        void Commit()
        {
            if (text.Text == shown) return;
            shown = text.Text;
            TryEdit(() => _model!.SetValue(entry, text.Text));
        }
        text.LostKeyboardFocus += (_, _) => Commit();
        text.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { text.Text = shown; e.Handled = true; }
        };
        text.Tag = new Action<object?>(value => { if (!text.IsKeyboardFocusWithin) text.Text = shown = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty; });
        return text;
    }

    private static TextBox ReadOnlyText(string value)
    {
        var text = new TextBox { Text = value, IsReadOnly = true, Focusable = true };
        text.Fore(ModernKeys.TextMuted);
        return text;
    }

    private FrameworkElement CreateActionEditor(WorkflowPropertyEntry entry)
    {
        var nodeId = _model?.SelectedNode?.Id;
        var generation = _generation;
        var button = Ui.Button(Convert.ToString(entry.Value, CultureInfo.CurrentCulture) ?? "打开编辑器…", "edit");
        button.IsEnabled = entry.ActionBlockReason.Length == 0;
        if (entry.ActionBlockReason.Length > 0)
        {
            button.ToolTip = entry.ActionBlockReason;
            ToolTipService.SetShowOnDisabled(button, true);
        }
        AutomationProperties.SetName(button, entry.DisplayName);
        button.Click += async (_, _) =>
        {
            if (generation != _generation || nodeId != _model?.SelectedNode?.Id) return;
            if (entry.HasActionHandler)
            {
                button.IsEnabled = false;
                try { await entry.ExecuteActionAsync(); }
                catch (Exception exception) when (exception is not OutOfMemoryException) { EditError?.Invoke(this, exception.Message); }
                finally { if (generation == _generation) button.IsEnabled = entry.ActionBlockReason.Length == 0; }
                return;
            }
            if (PropertyActionRequested is null) { EditError?.Invoke(this, "宿主未注册此属性的编辑窗口。"); return; }
            PropertyActionRequested.Invoke(this, new WorkflowPropertyActionRequest(nodeId!, entry.EditorKey!));
        };
        return button;
    }

    private FrameworkElement CreatePathEditor(WorkflowPropertyEntry entry)
    {
        var text = new TextBox { Text = Convert.ToString(entry.Value, CultureInfo.InvariantCulture) ?? string.Empty };
        var file = string.Equals(entry.EditorKey, WorkflowPropertyEditorKeys.FilePath, StringComparison.Ordinal);
        var browse = Ui.IconButton(file ? "file" : "folderOpen", $"浏览{entry.DisplayName}");
        browse.Margin = new Thickness(4, 0, 0, 0);
        browse.Height = double.NaN; // 随行高（主题控件高度），不按图标按钮固定 30 高。
        var shown = text.Text;
        void Commit()
        {
            if (text.Text == shown) return;
            shown = text.Text;
            TryEdit(() => _model!.SetValue(entry, text.Text));
        }
        text.LostKeyboardFocus += (_, _) => Commit();
        text.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        browse.Click += (_, _) =>
        {
            var title = string.IsNullOrWhiteSpace(entry.EditorDialogTitle) ? $"选择{entry.DisplayName}" : entry.EditorDialogTitle!;
            if (file)
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = title,
                    Filter = string.IsNullOrWhiteSpace(entry.EditorFilter) ? "所有文件|*.*" : entry.EditorFilter,
                    CheckFileExists = entry.EditorCheckExists,
                    Multiselect = false,
                    FileName = text.Text
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                text.Text = dialog.FileName;
            }
            else
            {
                if (!WorkflowFolderPicker.TrySelect(Window.GetWindow(this), title, text.Text, out var folder)) return;
                text.Text = folder;
            }
            Commit();
        };
        var grid = Ui.Grid("*,auto");
        grid.Children.Add(text.At(0, 0));
        grid.Children.Add(browse.At(0, 1));
        grid.Tag = new Action<object?>(value => { if (!text.IsKeyboardFocusWithin) text.Text = shown = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty; });
        return grid;
    }

    /// <summary>
    /// 工作流输入：左侧图标按钮表示来源（铅笔为固定值，链环为绑定），点击切换；右侧是固定值输入或绑定选择（下拉样式）。
    /// 切到绑定时立即打开绑定选择，取消时保持固定值。
    /// </summary>
    private FrameworkElement CreateInputEditor(WorkflowPropertyEntry entry)
    {
        var generation = _generation;
        var model = _model!;
        var node = model.SelectedNode;
        var bound = entry.GetInputSource() == WorkflowValueSource.Binding;
        var source = Ui.IconButton(bound ? "link" : "edit", bound ? "绑定上游输出（点击改为固定值）" : "固定值（点击改为绑定上游输出）");
        if (bound) source.Styled("Modern.PrimaryButton");
        source.MinWidth = 32;
        source.Padding = new Thickness(6, 0, 6, 0);
        source.Margin = new Thickness(0, 0, 4, 0);
        source.Height = double.NaN;
        AutomationProperties.SetName(source, bound ? "来源：绑定" : "来源：固定值");
        bool IsCurrent() => generation == _generation && ReferenceEquals(model, _model) && ReferenceEquals(node, model.SelectedNode);

        FrameworkElement value;
        if (bound)
        {
            var candidates = model.GetBindingCandidates(entry);
            var current = entry.GetInputBinding();
            var label = candidates.FirstOrDefault(item => item.ToBindingKey() == current)?.DisplayPath ?? current?.ToString() ?? "选择绑定…";
            var chevron = new Icon { Kind = "chevronDown", Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
            var content = new DockPanel();
            content.Children.Add(chevron.Dock(Dock.Right));
            var text = Ui.Text(label);
            text.Margin = new Thickness(0, 0, 8, 0);
            content.Children.Add(text);
            var button = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = label };
            button.Click += (_, _) =>
            {
                if (!IsCurrent()) return;
                var window = new WorkflowBindingSelectorWindow(candidates, entry.GetInputBinding(), this);
                if (window.ShowDialog() == true && window.SelectedCandidate is { } candidate && IsCurrent())
                    TryEdit(() => model.SetWorkflowInput(entry, WorkflowValueSource.Binding, null, candidate.ToBindingKey()), rebuild: true);
            };
            value = button;
        }
        else if (entry.CanEditInputLiteralAsText)
        {
            var text = new TextBox { Text = Convert.ToString(entry.GetInputLiteral(), CultureInfo.InvariantCulture) ?? string.Empty };
            void Commit()
            {
                if (!IsCurrent() || entry.GetInputSource() != WorkflowValueSource.Literal) return;
                if (text.Text == Convert.ToString(entry.GetInputLiteral(), CultureInfo.InvariantCulture)) return;
                TryEdit(() => model.SetWorkflowInput(entry, WorkflowValueSource.Literal, text.Text, null));
            }
            text.LostKeyboardFocus += (_, _) => Commit();
            text.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
            value = text;
        }
        else
            value = ReadOnlyText($"{WorkflowTypeText.Describe(entry.WorkflowInputType)}：请使用绑定或专用编辑器");
        source.Click += (_, _) =>
        {
            if (!IsCurrent()) return;
            if (entry.GetInputSource() == WorkflowValueSource.Binding)
            {
                TryEdit(() => model.SetWorkflowInput(entry, WorkflowValueSource.Literal, entry.GetInputLiteral(), null), rebuild: true);
                return;
            }
            var candidates = model.GetBindingCandidates(entry);
            if (candidates.Count == 0)
            {
                EditError?.Invoke(this, "当前节点没有可用的强类型绑定候选。");
                return;
            }
            var window = new WorkflowBindingSelectorWindow(candidates, entry.GetInputBinding(), this);
            if (window.ShowDialog() == true && window.SelectedCandidate is { } candidate && IsCurrent())
                TryEdit(() => model.SetWorkflowInput(entry, WorkflowValueSource.Binding, null, candidate.ToBindingKey()), rebuild: true);
        };
        var grid = Ui.Grid("auto,*");
        grid.Children.Add(source.At(0, 0));
        grid.Children.Add(value.At(0, 1));
        return grid;
    }

    private void EditScript(WorkflowPropertyEntry entry)
    {
        var page = WorkflowScriptEditorPageModel.CreateBuffer(Convert.ToString(entry.Value, CultureInfo.InvariantCulture));
        var workspace = new WorkflowCSharpScriptEditorControl { Page = page };
        var dialog = new WorkflowDialogWindow(this, $"C# 脚本 - {entry.DisplayName}", workspace, 1040, 700) { MinHeight = 480, ShowMaximize = true };
        dialog.Validate = () =>
        {
            if (workspace.CompilationState == WorkflowScriptCompilationState.Succeeded) return true;
            WorkflowMessage.Info(dialog, "保存前必须点击“编译”，并确保当前 C# 代码编译通过。", "尚未编译");
            return false;
        };
        dialog.Loaded += (_, _) => workspace.FocusEditor();
        if (dialog.ShowDialog() == true)
            TryEdit(() => _model!.SetValue(entry, page.Script), rebuild: true);
    }

    private void EditStructuredValue(WorkflowPropertyEntry entry)
    {
        if (WorkflowCollectionTableModel.TryCreate(entry, out var table) && table is not null)
        {
            EditCollectionTable(table, entry.DisplayName);
            return;
        }
        var editor = new TextBox
        {
            Text = entry.GetStructuredJson(),
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        editor.Styled("Modern.CodeBox");
        editor.ToolTip = "JSON 格式；保存时校验，格式不对会提示错误位置";
        var body = new DockPanel();
        body.Children.Add(editor);
        var dialog = new WorkflowDialogWindow(this, $"编辑 {entry.DisplayName}", body, 760, 560);
        dialog.Validate = () =>
        {
            try
            {
                System.Text.Json.JsonDocument.Parse(editor.Text).Dispose();
                return true;
            }
            catch (System.Text.Json.JsonException exception)
            {
                WorkflowMessage.Error(dialog, exception.Message, "JSON 格式错误");
                return false;
            }
        };
        if (dialog.ShowDialog() == true)
            TryEdit(() => _model!.SetStructuredJson(entry, editor.Text), rebuild: true);
    }

    private void EditCollectionTable(WorkflowCollectionTableModel table, string displayName)
    {
        var data = new DataTable();
        foreach (var column in table.Columns) data.Columns.Add(column, typeof(string));
        foreach (var row in table.Rows) data.Rows.Add(row.Cast<object>().ToArray());
        var grid = new DataGrid
        {
            ItemsSource = data.DefaultView,
            AutoGenerateColumns = true,
            CanUserAddRows = true,
            CanUserDeleteRows = true,
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        var remove = Ui.Button("删除选中行", "delete", () =>
        {
            foreach (var item in grid.SelectedItems.OfType<DataRowView>().ToArray()) item.Row.Delete();
        });
        grid.ToolTip = "在最后一行输入即可新增；选中行后按 Delete 或点“删除选中行”删除";
        var body = new DockPanel();
        body.Children.Add(grid);
        var dialog = new WorkflowDialogWindow(this, $"表格编辑 - {displayName}", body, 860, 580);
        dialog.AddFooterButton(remove);
        dialog.Validate = () => grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (dialog.ShowDialog() != true) return;
        var rows = data.Rows.Cast<DataRow>()
            .Where(row => row.RowState != DataRowState.Deleted)
            .Select(row => (IReadOnlyList<string>)data.Columns.Cast<DataColumn>()
                .Select(column => Convert.ToString(row[column], CultureInfo.InvariantCulture) ?? string.Empty)
                .ToArray())
            .ToArray();
        TryEdit(() => _model!.ApplyCollectionTable(table, rows), rebuild: true);
    }

    private void TryEdit(Action action, bool rebuild = false)
    {
        if (_building) return;
        var schema = _model is null ? null : SchemaKey();
        var inputs = _model is null ? null : InputStates();
        try
        {
            _editing = true;
            action();
        }
        catch (Exception exception) when (exception is FormatException or InvalidOperationException or ArgumentException
                                          or OverflowException or InvalidCastException or System.Text.Json.JsonException)
        {
            _editing = false;
            EditError?.Invoke(this, exception.Message);
            Rebuild(force: true);
            return;
        }
        finally
        {
            _editing = false;
        }
        if (_model is null) return;
        // 一次领域操作可能同时改变参数和依赖值（例如清空配置）：结构和输入来源都没变时只同步值，保留焦点。
        var sameShape = schema == SchemaKey() && inputs is not null && InputStates() is var now
            && now.Count == inputs.Count && inputs.All(pair => now.TryGetValue(pair.Key, out var state) && state == pair.Value);
        if (sameShape && !rebuild) Rebuild(force: false);
        else Dispatcher.BeginInvoke(new Action(() => Rebuild(force: !sameShape)));
    }

    /// <summary>把一行设为当前行：底色标出，底部显示它的说明。</summary>
    private void Select(PropertyRow row)
    {
        if (!ReferenceEquals(_current, row))
        {
            _current?.SetCurrent(false);
            _current = row;
            row.SetCurrent(true);
        }
        ShowDetails(row.Entry);
    }

    /// <summary>
    /// 一行参数：名称（按分组缩进，单行省略，悬停看全名和说明）+ 编辑器。名称列在所有行等宽，编辑器统一取主题控件高度，
    /// 所以每行同高、编辑器左缘对齐。点击或获得焦点时成为当前行，底部显示说明。
    /// </summary>
    private sealed class PropertyRow : Border
    {
        private readonly Grid _grid = new();
        private FrameworkElement _editor;
        private bool _current;

        public PropertyRow(WorkflowPropertyPanel owner, WorkflowPropertyEntry entry, FrameworkElement editor)
        {
            Entry = entry;
            _editor = editor;
            Padding = new Thickness(0, 2, 4, 2);
            Margin = new Thickness(0);
            Background = Brushes.Transparent;
            SetResourceReference(CornerRadiusProperty, ModernKeys.RadiusSmall);
            // 名称列：占 2/5，但不窄于 84、不宽于 150；分组缩进只吃名称列。
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 84, MaxWidth = 150 });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            var label = Ui.Text(entry.DisplayName);
            _label = label;
            MarkModified(entry);
            label.Margin = new Thickness(ChevronWidth + entry.GroupPath.Count * IndentStep, 0, 8, 0);
            label.ToolTip = string.IsNullOrWhiteSpace(entry.Description) ? entry.DisplayName : entry.DisplayName + Environment.NewLine + entry.Description;
            _grid.Children.Add(label);
            Place(editor);
            Child = _grid;
            MouseEnter += (_, _) => Paint();
            MouseLeave += (_, _) => Paint();
            AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => owner.Select(this)), true);
            // 右键“恢复默认值”：经同一提交路径写回新建节点时的取值，可撤销。
            if (entry.HasDefault && !entry.IsReadOnly)
            {
                var reset = new MenuItem();
                reset.Click += (_, _) => owner.TryEdit(() => owner._model!.SetValue(Entry, Entry.DefaultValue));
                ContextMenu = new ContextMenu { Items = { reset } };
                ContextMenuOpening += (_, _) => { reset.Header = $"恢复默认值（{Entry.DefaultText}）"; reset.IsEnabled = Entry.IsModified; };
            }
            AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => owner.Select(this)), true);
        }

        // 编辑器统一高度、垂直居中；开关类保持自身大小靠左。
        private void Place(FrameworkElement editor)
        {
            editor.VerticalAlignment = VerticalAlignment.Center;
            if (editor is CheckBox) editor.HorizontalAlignment = HorizontalAlignment.Left;
            else
            {
                editor.SetResourceReference(HeightProperty, ModernKeys.ControlHeight);
                if (editor is Button) editor.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            _grid.Children.Add(editor.At(0, 1));
        }

        public void SetCurrent(bool current)
        {
            _current = current;
            Paint();
        }

        private void Paint()
        {
            if (_current) this.Back(ModernKeys.AccentSoft);
            else if (IsMouseOver) this.Back(ModernKeys.Hover);
            else Background = Brushes.Transparent;
        }

        public WorkflowPropertyEntry Entry { get; private set; }
        private readonly TextBlock _label;

        // 已修改的参数名用强调色。
        private void MarkModified(WorkflowPropertyEntry entry)
        {
            if (entry.IsModified) _label.Fore(ModernKeys.Accent); else _label.Fore(ModernKeys.Text);
        }

        public void ReplaceEditor(FrameworkElement editor)
        {
            _grid.Children.Remove(_editor);
            _editor = editor;
            Place(editor);
        }

        /// <summary>同步值；正在编辑（有焦点）的编辑器不动。</summary>
        public void Refresh(WorkflowPropertyEntry entry)
        {
            Entry = entry;
            MarkModified(entry);
            if (_editor.IsKeyboardFocusWithin) return;
            switch (_editor)
            {
                case TextBox { IsReadOnly: true } text:
                    text.Text = Convert.ToString(entry.Value, CultureInfo.CurrentCulture) ?? string.Empty;
                    break;
                case FrameworkElement { Tag: Action<object?> update }:
                    update(entry.Value);
                    break;
                case CheckBox check:
                    check.IsChecked = entry.Value is true;
                    break;
                case NumberBox number:
                    number.Value = ToDouble(entry.Value);
                    break;
                case ComboBox combo when entry.EditorKind == WorkflowPropertyEditorKind.Choice:
                    combo.SelectedItem = entry.Choices.FirstOrDefault(choice => Equals(choice.Value, entry.Value));
                    break;
                case ComboBox combo:
                    combo.SelectedItem = entry.Value;
                    break;
            }
        }
    }
}
