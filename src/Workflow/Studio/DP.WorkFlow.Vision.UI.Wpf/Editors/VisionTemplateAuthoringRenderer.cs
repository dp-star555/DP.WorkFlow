using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DP.WorkFlow.UI;
using DP.WorkFlow.UI.Wpf;
using ModernUI.Wpf;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>左侧节点属性，右侧原生画布；制作、测试和错误状态固定显示。</summary>
public sealed class VisionTemplateAuthoringRenderer : IWorkflowWpfNodeEditorPageRenderer
{
    /// <inheritdoc/>
    public string RendererKey => VisionTemplateAuthoringPageModel.RendererKey;
    /// <inheritdoc/>
    public Type ModelType => typeof(VisionTemplateAuthoringPageModel);
    /// <inheritdoc/>
    public FrameworkElement CreateElement(WorkflowNodeEditorPageDescriptor page) => new VisionTemplateWorkspaceControl((VisionTemplateAuthoringPageModel)page.Model);
}

/// <summary>
/// 模板制作工作区：左边按分组的属性（下拉、开关、文本、动作按钮、只读值）和四条状态（制作、制作校验、测试、问题），右边原生画布。
/// 颜色全部取 ModernUI 资源，换主题时跟随。
/// </summary>
internal sealed class VisionTemplateWorkspaceControl : Grid, IDisposable
{
    private readonly VisionTemplateAuthoringPageModel _model;
    private readonly VisionFrameEditorControl _frame;
    private readonly StackPanel _properties = new();
    private readonly TextBlock _buildState = State("TemplateBuildState");
    private readonly TextBlock _buildVerification = State("TemplateBuildVerification");
    private readonly TextBlock _testState = State("TemplateTestState");
    private readonly TextBlock _issue = State("TemplateFailure");
    private readonly List<(WorkflowPropertyEntry Entry, Button Button)> _actions = new();
    private readonly List<(WorkflowPropertyEntry Entry, TextBlock Text)> _readOnly = new();
    private readonly Dictionary<string, Action<WorkflowPropertyEntry>> _updaters = new(StringComparer.Ordinal);
    private IDisposable? _clock;
    private bool _running, _disposed, _syncing;
    private string _operation = "";
    private string _schema = "";
    private long _revision = -1;
    private int _generation;
    private IReadOnlyList<VisionTemplateResourceChoice>? _listed;
    private string _reference = "";

    internal VisionTemplateWorkspaceControl(VisionTemplateAuthoringPageModel model)
    {
        _model = model;
        MinWidth = 620;
        SetResourceReference(BackgroundProperty, ModernKeys.Background);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360), MinWidth = 300 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 280 });
        _frame = new VisionFrameEditorControl(model.Frame, templatePane: false,
            pick: p => { try { model.Pick(p); RefreshProperties(); } catch (Exception ex) { model.Draft.ReportFailure(ex); } RefreshState(); },
            picking: () => model.IsPicking || model.IsOperating);
        SetColumn(_frame, 2);
        Children.Add(_frame);
        var splitter = new GridSplitter
        {
            Width = 8, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = System.Windows.Media.Brushes.Transparent, Focusable = false
        };
        SetColumn(splitter, 1);
        Children.Add(splitter);

        var scroll = new ScrollViewer { Content = _properties, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var propertiesCard = new Card { Header = "模板参数", Content = scroll, Padding = new Thickness(8, 4, 8, 8) };
        var states = new StackPanel();
        foreach (var state in new[] { _buildState, _buildVerification, _testState, _issue }) states.Children.Add(state);
        var statesCard = new Card { Header = "状态", Content = new ScrollViewer { Content = states, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Margin = new Thickness(0, 8, 0, 0) };
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(280) });
        left.Children.Add(propertiesCard);
        SetRow(statesCard, 1);
        left.Children.Add(statesCard);
        Children.Add(left);

        bool opened = false;
        Loaded += async (_, _) =>
        {
            if (_disposed) return;
            _clock ??= WorkflowRefreshClock.Subscribe(this, OnClock);
            if (opened) return;
            opened = true;
            await Run(model.OpenAsync, "读取模板");
        };
        RefreshProperties();
        RefreshState();
        model.Frame.RegisterViewLifetime(Dispose);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _clock?.Dispose();
        _frame.Dispose();
    }

    private void OnClock()
    {
        if (_disposed) return;
        if (_revision != _model.Draft.EditRevision || !ReferenceEquals(_listed, _model.Draft.Resources) || _reference != _model.Template.TemplateReference)
            RefreshProperties();
        RefreshState();
    }

    private async Task Run(Func<Task> action, string operation, bool pageOwnsOperation = false)
    {
        if (_running || _model.Draft.IsBusy || _model.Draft.IsDisposed) return;
        _running = true;
        if (!pageOwnsOperation) _model.IsOperating = true;
        _operation = operation;
        RefreshState();
        try { await action(); }
        catch (Exception ex) { _model.Draft.ReportFailure(ex); }
        finally
        {
            _running = false;
            _model.IsOperating = false;
            if (!_disposed && !_model.Draft.IsDisposed) { RefreshProperties(); RefreshState(); _frame.RefreshPreview(); }
        }
    }

    /// <summary>
    /// 属性结构（名称、类型、分组、候选、范围、只读）未变时只同步值，保留编辑器、焦点和滚动位置；结构变化时才重建。
    /// 有键盘焦点的编辑器不回写，避免打断正在输入的内容。
    /// </summary>
    private void RefreshProperties()
    {
        if (_model.Draft.IsDisposed) return;
        _revision = _model.Draft.EditRevision;
        _reference = _model.Template.TemplateReference;
        _listed = _model.Draft.Resources;
        var entries = _model.Properties(ExecuteCommand);
        var schema = Schema(entries);
        if (schema == _schema)
        {
            _syncing = true;
            try
            {
                foreach (var entry in entries)
                    if (_updaters.TryGetValue(entry.Name, out var update)) update(entry);
            }
            finally
            {
                _syncing = false;
            }
            return;
        }
        _schema = schema;
        int generation = ++_generation;
        _properties.Children.Clear();
        _actions.Clear();
        _readOnly.Clear();
        _updaters.Clear();
        foreach (var group in entries.GroupBy(p => p.Category))
        {
            var fields = new StackPanel();
            foreach (var entry in group) fields.Children.Add(CreateRow(entry, generation));
            var expander = new Expander { Header = group.Key, Content = fields, IsExpanded = true, Margin = new Thickness(0, 4, 0, 4) };
            _properties.Children.Add(expander);
        }
    }

    private FrameworkElement CreateRow(WorkflowPropertyEntry entry, int generation)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2), MinHeight = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var label = new TextBlock { Text = entry.DisplayName, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 8, 0), ToolTip = entry.Description };
        row.Children.Add(label);
        FrameworkElement editor;
        var current = entry;
        if (entry.EditorKind == WorkflowPropertyEditorKind.Action)
        {
            var button = new Button { Content = Convert.ToString(entry.Value) ?? "执行", HorizontalAlignment = HorizontalAlignment.Stretch };
            _actions.Add((entry, button));
            button.Click += async (_, _) =>
            {
                if (generation != _generation || _running || _model.Draft.IsDisposed) return;
                try { await current.ExecuteActionAsync(); }
                catch (Exception ex) { _model.Draft.ReportFailure(ex); RefreshState(); }
            };
            _updaters[entry.Name] = next =>
            {
                current = next;
                var index = _actions.FindIndex(item => ReferenceEquals(item.Button, button));
                if (index >= 0) _actions[index] = (next, button);
            };
            editor = button;
        }
        else if (entry.EditorKind == WorkflowPropertyEditorKind.ReadOnly)
        {
            var text = new TextBlock { Text = Convert.ToString(entry.Value), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, ModernKeys.TextMuted);
            _readOnly.Add((entry, text));
            _updaters[entry.Name] = next =>
            {
                var index = _readOnly.FindIndex(item => ReferenceEquals(item.Text, text));
                if (index >= 0) _readOnly[index] = (next, text);
                text.Text = Convert.ToString(next.Value);
            };
            editor = text;
        }
        else if (entry.EditorKind is WorkflowPropertyEditorKind.Choice or WorkflowPropertyEditorKind.Enum)
        {
            var choices = Choices(entry);
            var combo = new ComboBox { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(c => Equals(c.Value, entry.Value)) };
            combo.SelectionChanged += (_, _) =>
            {
                if (_syncing || generation != _generation || combo.SelectedItem is not WorkflowPropertyChoice choice) return;
                Edit(() => current.SetValue(choice.Value));
            };
            _updaters[entry.Name] = next =>
            {
                current = next;
                if (!combo.IsKeyboardFocusWithin) combo.SelectedItem = choices.FirstOrDefault(c => Equals(c.Value, next.Value));
            };
            editor = combo;
        }
        else if (entry.EditorKind == WorkflowPropertyEditorKind.Boolean)
        {
            var toggle = new CheckBox { IsChecked = entry.Value is true, VerticalAlignment = VerticalAlignment.Center };
            toggle.Click += (_, _) => { if (generation == _generation) Edit(() => current.SetValue(toggle.IsChecked == true)); };
            _updaters[entry.Name] = next => { current = next; toggle.IsChecked = next.Value is true; };
            editor = toggle;
        }
        else
        {
            var accepted = Convert.ToString(entry.Value, CultureInfo.InvariantCulture) ?? "";
            var text = new TextBox { Text = accepted, VerticalContentAlignment = VerticalAlignment.Center, IsReadOnly = entry.IsReadOnly };
            void Commit()
            {
                if (generation != _generation || _model.Draft.IsDisposed || text.Text == accepted) return;
                try { current.SetValue(text.Text); accepted = text.Text; RefreshState(); }
                catch (Exception ex) { text.Text = accepted; _model.Draft.ReportFailure(ex); RefreshState(); }
            }
            text.LostKeyboardFocus += (_, _) => Commit();
            text.KeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; }
                else if (e.Key == System.Windows.Input.Key.Escape) { text.Text = accepted; e.Handled = true; }
            };
            _updaters[entry.Name] = next =>
            {
                current = next;
                if (text.IsKeyboardFocusWithin) return;
                accepted = Convert.ToString(next.Value, CultureInfo.InvariantCulture) ?? "";
                text.Text = accepted;
            };
            editor = text;
        }
        editor.ToolTip ??= entry.Description;
        SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }

    private static IReadOnlyList<WorkflowPropertyChoice> Choices(WorkflowPropertyEntry entry) =>
        entry.EditorKind == WorkflowPropertyEditorKind.Choice
            ? entry.Choices
            : Enum.GetValues(entry.ValueType).Cast<object>().Select(v => new WorkflowPropertyChoice(v.ToString()!, v)).ToArray();

    private static string Schema(IReadOnlyList<WorkflowPropertyEntry> entries) => string.Join("\u001f", entries.Select(e => string.Join("\u001e",
        e.Name, e.EditorKind, e.ValueType.FullName, e.DisplayName, e.Category, e.IsReadOnly, e.NumberMinimum, e.NumberMaximum,
        string.Join("\u001c", e.Choices.Select(c => c.Label + "\u001b" + c.Value)))));

    private void Edit(Action action)
    {
        try { action(); RefreshProperties(); RefreshState(); }
        catch (Exception ex) { _model.Draft.ReportFailure(ex); RefreshState(); }
    }

    private async Task ExecuteCommand(EVisionTemplateAuthoringCommand command)
    {
        if (_model.CommandBlockReason(command).Length != 0) return;
        string? path = null;
        if (command is EVisionTemplateAuthoringCommand.Import or EVisionTemplateAuthoringCommand.ReadSample or EVisionTemplateAuthoringCommand.ReadTestImage)
        {
            var file = new Microsoft.Win32.OpenFileDialog
            {
                Filter = command == EVisionTemplateAuthoringCommand.Import
                    ? "模板清单|manifest.json|JSON|*.json" : "图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.pgm|所有文件|*.*"
            };
            if (file.ShowDialog(Window.GetWindow(this)) != true) return;
            path = file.FileName;
        }
        await Run(async () =>
        {
            await _model.ExecuteAsync(command, path);
            if (command == EVisionTemplateAuthoringCommand.Test) _frame.SetView(5);
            else if (command == EVisionTemplateAuthoringCommand.ReadTestImage) _frame.SetView(3);
            else if (command != EVisionTemplateAuthoringCommand.Refresh) _frame.SetView(4);
        }, command switch { EVisionTemplateAuthoringCommand.Test => "测试匹配", EVisionTemplateAuthoringCommand.Build => "生成模型", _ => "处理模板" }, pageOwnsOperation: true);
    }

    private void RefreshState()
    {
        if (_model.Draft.IsDisposed) return;
        var draft = _model.Draft;
        _properties.IsEnabled = !_running && !draft.IsBusy;
        foreach (var (entry, text) in _readOnly) { text.Text = Convert.ToString(entry.Value); text.ToolTip = text.Text; }
        foreach (var (entry, button) in _actions)
        {
            button.Content = entry.Value;
            button.IsEnabled = !_running && entry.ActionBlockReason.Length == 0;
            button.ToolTip = entry.ActionBlockReason.Length == 0 ? entry.Description : entry.ActionBlockReason;
        }
        _buildState.Text = "制作：" + (_running ? "正在" + _operation + "…" : draft.BuildState) + "\n" + (_model.CanCommit ? "可以应用" : _model.CommitBlockReason);
        Tone(_buildState, draft.IsBuilt ? ModernKeys.Success : ModernKeys.Text);
        _buildVerification.Text = draft.BuildVerificationState + "\n" + draft.BuildVerificationSummary;
        Tone(_buildVerification, draft.BuildVerificationResult is { Found: true } ? ModernKeys.Success : draft.IsBuilt ? ModernKeys.Warning : ModernKeys.Text);
        _buildVerification.ToolTip = _buildVerification.Text;
        _testState.Text = _model.TestStatus;
        _testState.ToolTip = _testState.Text;
        Tone(_testState, draft.TrialResult is { Found: true } ? ModernKeys.Success : draft.TrialResult != null ? ModernKeys.Warning : ModernKeys.Text);
        _issue.Text = draft.Failure.Length > 0 ? "失败原因：" + draft.Failure : _model.IsPicking ? _model.PickMode : _model.TestBlockReason;
        Tone(_issue, draft.Failure.Length > 0 ? ModernKeys.Error : ModernKeys.Warning);
        _issue.ToolTip = _issue.Text;
    }

    private static void Tone(TextBlock text, string key) => text.SetResourceReference(TextBlock.ForegroundProperty, key);

    private static TextBlock State(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
}
