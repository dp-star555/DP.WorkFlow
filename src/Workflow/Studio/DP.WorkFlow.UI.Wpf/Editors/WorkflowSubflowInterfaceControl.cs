using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 节点窗口“输入输出”页：编辑复合节点子流程的输入和输出。
/// 输入的来源选父画布中本节点之前的节点输出（类型跟随来源），或用手动值（整数、小数、布尔、文本）；子画布中通过“启动节点.名称”读取。
/// 输出的来源选子画布中的节点输出，父画布中通过“本节点.名称”读取。
/// 每一项是可展开的一行：收起时显示名称和摘要，展开后逐行编辑名称 / 来源 / 类型 / 值。修改后按位置复用已有行，只更新文字。
/// </summary>
internal sealed class WorkflowSubflowInterfaceControl : ScrollViewer
{
    private static readonly E_WorkflowSubflowValueType[] ValueTypes = Polyfill.GetEnumValues<E_WorkflowSubflowValueType>();

    private readonly WorkflowSubflowInterfacePageModel _model;
    private readonly StackPanel _inputs = new();
    private readonly StackPanel _outputs = new();
    private readonly TextBlock _noInputs = Ui.Muted("还没有输入。");
    private readonly TextBlock _noOutputs = Ui.Muted("还没有输出。");
    private bool _refreshQueued;
    private bool _loaded;

    public WorkflowSubflowInterfaceControl(WorkflowSubflowInterfacePageModel model)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var body = new StackPanel { Margin = new Thickness(2, 0, 6, 0) };
        body.Children.Add(Header("输入", "添加输入",
            "来源选父画布中本节点之前的节点输出，类型自动跟随来源；不选来源时使用手动值。子画布中绑定“启动节点.名称”读取。",
            () => _model.AddInput()));
        _noInputs.Margin = new Thickness(0, 4, 0, 8);
        body.Children.Add(_noInputs);
        body.Children.Add(_inputs);
        body.Children.Add(Header("输出", "添加输出",
            "来源选子画布中的节点输出，类型自动跟随来源。父画布中绑定“本节点.名称”读取。",
            () => _model.AddOutput()));
        _noOutputs.Margin = new Thickness(0, 4, 0, 8);
        body.Children.Add(_noOutputs);
        body.Children.Add(_outputs);
        Content = body;
        _model.Changed += OnModelChanged;
        Unloaded += (_, _) => _model.Changed -= OnModelChanged;
        Loaded += (_, _) =>
        {
            _model.Changed -= OnModelChanged;
            _model.Changed += OnModelChanged;
            RefreshRows();
        };
        RefreshRows();
        _loaded = true;
    }

    private void OnModelChanged(object? sender, EventArgs e)
    {
        // 修改常由行里的输入框提交触发，推迟到事件结束后刷新。
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(new Action(RefreshRows), DispatcherPriority.Background);
    }

    private void RefreshRows()
    {
        _refreshQueued = false;
        Sync(_inputs, _noInputs, _model.Inputs.Count, input: true);
        Sync(_outputs, _noOutputs, _model.Outputs.Count, input: false);
        for (var i = 0; i < _model.Inputs.Count; i++) ((Item)_inputs.Children[i]).Show(_model.Inputs[i]);
        for (var i = 0; i < _model.Outputs.Count; i++) ((Item)_outputs.Children[i]).Show(_model.Outputs[i]);
    }

    // 行数和模型对齐：多了去掉末尾的，少了在末尾加（新加的一项展开，方便直接填写）。
    private void Sync(StackPanel list, TextBlock empty, int count, bool input)
    {
        while (list.Children.Count > count) list.Children.RemoveAt(list.Children.Count - 1);
        while (list.Children.Count < count)
        {
            var item = new Item(this, input) { Index = list.Children.Count };
            item.SetOpen(_loaded);
            list.Children.Add(item);
        }
        empty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChooseInputSource(Item item)
    {
        var index = item.Index;
        var menu = new ContextMenu();
        menu.Items.Add(Ui.MenuItem("选择父画布中的来源…", () =>
        {
            var window = new WorkflowBindingSelectorWindow(_model.GetInputCandidates(), _model.Inputs[index].Source, this);
            if (window.ShowDialog() == true && window.SelectedCandidate is { } candidate)
                _model.SetInputSource(index, candidate.ToBindingKey());
        }, "link"));
        menu.Items.Add(Ui.MenuItem("使用手动值", () => _model.SetInputSource(index, null), "edit"));
        Ui.ShowMenu(item.Source, menu);
    }

    private void ChooseInputType(Item item)
    {
        var index = item.Index;
        if (_model.Inputs[index].IsBound) return;
        var menu = new ContextMenu();
        foreach (var type in ValueTypes)
        {
            var entry = Ui.MenuItem(WorkflowSubflowInput.DisplayName(type), () => _model.SetInputValueType(index, type));
            entry.IsChecked = type == _model.Inputs[index].ValueType;
            menu.Items.Add(entry);
        }
        Ui.ShowMenu(item.Type, menu);
    }

    private void ChooseOutputSource(Item item)
    {
        var index = item.Index;
        var window = new WorkflowBindingSelectorWindow(_model.GetOutputCandidates(), _model.Outputs[index].Source, this);
        if (window.ShowDialog() == true && window.SelectedCandidate is { } candidate)
            _model.SetOutputSource(index, candidate.ToBindingKey());
    }

    private static FrameworkElement Header(string title, string addText, string hint, Action add)
    {
        var heading = Ui.Bold(title);
        heading.VerticalAlignment = VerticalAlignment.Center;
        var row = Ui.Row(8, heading, Ui.Link(addText, "plus", add));
        var note = Ui.Caption(hint, wrap: true);
        note.Margin = new Thickness(0, 2, 0, 0);
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        panel.Children.Add(row);
        panel.Children.Add(note);
        return panel;
    }

    /// <summary>一项输入或输出：可展开收起的一行，项与项之间一条分隔线。</summary>
    private sealed class Item : Border
    {
        private readonly WorkflowSubflowInterfaceControl _owner;
        private readonly bool _input;
        private readonly Grid _details;
        private readonly TextBlock _chevron = Ui.Muted();
        private readonly TextBlock _title = Ui.Bold();
        private readonly TextBlock _summary = Ui.Muted();
        private readonly TextBox _name;
        private readonly TextBox _value;
        private readonly TextBlock _valueCaption;

        public Item(WorkflowSubflowInterfaceControl owner, bool input)
        {
            _owner = owner;
            _input = input;
            BorderThickness = new Thickness(0, 0, 0, 1);
            this.SetResourceReference(BorderBrushProperty, ModernKeys.Line);

            var delete = Ui.Link("删除", "delete", () =>
            {
                if (_input) owner._model.RemoveInput(Index);
                else owner._model.RemoveOutput(Index);
            });
            _chevron.Margin = new Thickness(0, 0, 6, 0);
            _title.Margin = new Thickness(0, 0, 10, 0);
            _summary.TextTrimming = TextTrimming.CharacterEllipsis;
            foreach (var text in new[] { _chevron, _title, _summary }) text.VerticalAlignment = VerticalAlignment.Center;
            var header = new DockPanel { Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 4, 0, 4) };
            header.Children.Add(delete.Dock(Dock.Right));
            header.Children.Add(_chevron.Dock(Dock.Left));
            header.Children.Add(_title.Dock(Dock.Left));
            header.Children.Add(_summary);
            header.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject source && IsWithin(source, delete)) return;
                SetOpen(_details!.Visibility != Visibility.Visible);
            };

            _details = Ui.Grid("auto,*", "auto,auto,auto,auto");
            _details.Margin = new Thickness(18, 0, 4, 8);
            _name = Input(text =>
            {
                if (_input) owner._model.RenameInput(Index, text);
                else owner._model.RenameOutput(Index, text);
            });
            Source = Ui.Link(string.Empty);
            Source.HorizontalAlignment = HorizontalAlignment.Left;
            Source.Click += (_, _) =>
            {
                if (_input) owner.ChooseInputSource(this);
                else owner.ChooseOutputSource(this);
            };
            Type = Ui.Link(string.Empty);
            Type.HorizontalAlignment = HorizontalAlignment.Left;
            if (_input) Type.Click += (_, _) => owner.ChooseInputType(this);
            _value = Input(text => owner._model.SetInputValue(Index, text));
            AddRow(0, "名称", _name);
            AddRow(1, "来源", Source);
            AddRow(2, "类型", Type);
            _valueCaption = AddRow(3, "值", _value);

            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(_details);
            Child = stack;
        }

        public Button Source { get; }

        public Button Type { get; }

        /// <summary>在列表中的位置，也是模型里这一项的序号。</summary>
        public int Index { get; set; }

        public void SetOpen(bool open)
        {
            _details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _chevron.Text = open ? "▾" : "▸";
        }

        public void Show(WorkflowSubflowInputRow input)
        {
            SetName(input.Name);
            SetLink(Source, input.SourceText + "  ▾");
            if (input.IsBound)
            {
                // 绑定来源时类型跟随来源，不能修改，也没有手动值。
                SetSummary($"{input.SourceText} · {input.TypeText}");
                SetLink(Type, input.TypeText + "（跟随来源）");
                Type.IsEnabled = false;
            }
            else
            {
                var type = WorkflowSubflowInput.DisplayName(input.ValueType);
                SetSummary($"{type} = {input.ValueText}");
                SetLink(Type, type + "  ▾");
                Type.IsEnabled = true;
                SetInput(_value, input.ValueText);
            }
            _value.Visibility = _valueCaption.Visibility = input.IsBound ? Visibility.Collapsed : Visibility.Visible;
        }

        public void Show(WorkflowSubflowOutputRow output)
        {
            SetName(output.Name);
            SetSummary(output.Source.HasValue ? $"{output.SourceText} · {output.TypeText}" : "未选择来源");
            SetLink(Source, output.SourceText + "  ▾");
            SetLink(Type, output.TypeText);
            Type.IsEnabled = false;
            _value.Visibility = _valueCaption.Visibility = Visibility.Collapsed;
        }

        private void SetName(string text)
        {
            if (_title.Text != text) _title.Text = text;
            SetInput(_name, text);
        }

        private void SetSummary(string text)
        {
            if (_summary.Text == text) return;
            _summary.Text = text;
            _summary.ToolTip = text;
        }

        private static void SetLink(Button link, string text)
        {
            if (Equals(link.Content, text)) return;
            link.Content = text;
            link.ToolTip = text;
        }

        // 正在编辑的框不覆盖，免得打字时被刷新打断。
        private static void SetInput(TextBox input, string text)
        {
            if (!input.IsKeyboardFocusWithin && input.Text != text) input.Text = text;
        }

        private TextBlock AddRow(int row, string caption, FrameworkElement content)
        {
            var label = Ui.Muted(caption);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 4, 12, 4);
            content.Margin = new Thickness(0, 2, 0, 2);
            _details.Children.Add(label.At(row, 0));
            _details.Children.Add(content.At(row, 1));
            return label;
        }

        // 回车或离开时提交。
        private static TextBox Input(Action<string> commit)
        {
            var input = new TextBox();
            var committed = string.Empty;
            input.GotKeyboardFocus += (_, _) => committed = input.Text;
            input.LostKeyboardFocus += (_, _) =>
            {
                if (input.Text != committed) commit(input.Text);
            };
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                committed = input.Text;
                commit(input.Text);
                e.Handled = true;
            };
            return input;
        }

        private static bool IsWithin(DependencyObject source, DependencyObject ancestor)
        {
            for (var current = source; current is not null; current = current is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
                if (ReferenceEquals(current, ancestor)) return true;
            return false;
        }
    }
}
