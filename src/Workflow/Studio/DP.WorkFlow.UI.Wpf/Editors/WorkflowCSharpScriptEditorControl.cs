using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ModernUI.Wpf;
using ScriptEngine;
using ScriptEngine.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 工作流 C# 脚本编辑区：命令行（编译 / using / DLL 引用 / 补全 / 格式化 / 查找 / 上下文）、Roslyn 编辑器、
/// 诊断列表（点击跳到对应行）和编译状态。节点窗口和独立脚本弹窗只需绑定 <see cref="Page"/>。
/// </summary>
public sealed class WorkflowCSharpScriptEditorControl : UserControl
{
    private readonly RoslynScriptEditorControl _editor = new() { Name = "ScriptCodeEditor" };
    private readonly ListBox _diagnostics = new() { Name = "ScriptDiagnostics", MaxHeight = 120, BorderThickness = new Thickness(0) };
    private readonly Border _feedback = new() { Name = "ScriptFeedback", BorderThickness = new Thickness(0, 1, 0, 0) };
    private readonly TextBlock _status = Ui.Caption();
    private readonly Pill _state = new() { ShowDot = true };
    private readonly Button _compile;
    private readonly Button _references;
    private WorkflowScriptEditorPageModel? _page;
    private WorkflowCSharpScriptEditorSession? _session;
    private IReadOnlyList<RoslynScriptDiagnostic>? _renderedDiagnostics;
    private bool _renderedStale;
    private WorkflowScriptCompilationState _renderedState = WorkflowScriptCompilationState.NotCompiled;
    private bool _binding;
    private bool _focusPending;
    private Window? _ownerWindow;

    /// <summary>创建脚本编辑区。</summary>
    public WorkflowCSharpScriptEditorControl()
    {
        Name = nameof(WorkflowCSharpScriptEditorControl);
        _compile = Ui.Primary("编译", "play", () => _ = CompileAsync()).Tip("编译并检查脚本（F5）");
        _references = Ui.Button("DLL 引用", "link", ManageReferences).Tip("管理脚本引用的 DLL");
        _references.Visibility = Visibility.Collapsed;
        var commands = Ui.Row(6,
            _compile,
            Ui.Separator(),
            Ui.Button("using", "columns", ManageUsings).Tip("管理 using 命名空间"),
            _references,
            Ui.Button("补全", "search", () => _ = ShowCompletionsAsync()).Tip("代码补全（Ctrl+Space）"),
            Ui.Button("格式化", "flow", () => _editor.FormatDocument()).Tip("格式化文档（Ctrl+Shift+F）"),
            Ui.Button("查找", "search", () => _editor.ShowFindReplace()).Tip("查找 / 替换（Ctrl+F / Ctrl+H）"),
            Ui.Button("上下文", "info", ShowContext).Tip("脚本里可以用的上下文 API"));
        var stateRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        stateRow.Children.Add(_state.Dock(Dock.Right));
        stateRow.Children.Add(commands);

        _editor.SetResourceReference(BackgroundProperty, ModernKeys.Surface);
        _editor.SetResourceReference(ForegroundProperty, ModernKeys.Text);
        _editor.TextChanged += OnEditorTextChanged;
        _editor.CompletionRequested += (_, _) => _ = ShowCompletionsAsync();
        var editorFrame = new Border { BorderThickness = new Thickness(1), Child = _editor, ClipToBounds = true };
        editorFrame.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);
        editorFrame.SetResourceReference(Border.CornerRadiusProperty, ModernKeys.Radius);

        _diagnostics.Background = System.Windows.Media.Brushes.Transparent;
        _diagnostics.SetResourceReference(ForegroundProperty, ModernKeys.Text);
        _diagnostics.MouseDoubleClick += (_, _) => RevealSelectedDiagnostic();
        _diagnostics.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            RevealSelectedDiagnostic();
            e.Handled = true;
        };
        _diagnostics.SelectionChanged += (_, _) => RevealSelectedDiagnostic(focus: false);
        _status.Margin = new Thickness(2, 6, 0, 0);
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        var feedback = new DockPanel();
        feedback.Children.Add(_status.Dock(Dock.Bottom));
        feedback.Children.Add(_diagnostics);
        _feedback.Child = feedback;
        _feedback.Padding = new Thickness(0, 6, 0, 0);
        _feedback.Margin = new Thickness(0, 8, 0, 0);
        _feedback.SetResourceReference(Border.BorderBrushProperty, ModernKeys.Line);

        var layout = new DockPanel { Name = "ScriptWorkspace" };
        layout.Children.Add(stateRow.Dock(Dock.Top));
        layout.Children.Add(_feedback.Dock(Dock.Bottom));
        layout.Children.Add(editorFrame);
        Content = layout;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F5 || Keyboard.Modifiers != ModifierKeys.None) return;
            _ = CompileAsync();
            e.Handled = true;
        };
        IsVisibleChanged += (_, _) => QueueInitialFocus();
        Loaded += (_, _) => QueueInitialFocus();
        Loaded += (_, _) =>
        {
            // 编辑器随所在窗口关闭而释放；在标签页间切换（Unloaded/Loaded）时保持可用。
            if (_ownerWindow is not null || Ui.WindowOf(this) is not { } window) return;
            _ownerWindow = window;
            window.Closed += (_, _) => _editor.Dispose();
        };
        UpdateView();
    }

    /// <summary>绑定的脚本页面；重新绑定会解除旧的状态会话。</summary>
    public WorkflowScriptEditorPageModel? Page
    {
        get => _page;
        set
        {
            if (ReferenceEquals(_page, value)) return;
            if (_session is not null) _session.Changed -= OnSessionChanged;
            _page = value;
            _session = value is null ? null : new WorkflowCSharpScriptEditorSession(value);
            if (_session is not null) _session.Changed += OnSessionChanged;
            _binding = true;
            try
            {
                _editor.ScriptText = value?.Script ?? string.Empty;
                _editor.ResetHistory();
                _editor.ScriptEnvironment = WorkflowCSharpScriptEditorModel.CreateEnvironment(value?.ReferencePaths);
            }
            finally
            {
                _binding = false;
            }
            _editor.ShowDiagnostics(Array.Empty<RoslynScriptDiagnostic>());
            _references.Visibility = value?.SupportsReferenceManagement == true ? Visibility.Visible : Visibility.Collapsed;
            _focusPending = value is not null;
            _renderedDiagnostics = null;
            UpdateView();
            QueueInitialFocus();
        }
    }

    /// <summary>已经反映到界面的编译状态。</summary>
    public WorkflowScriptCompilationState CompilationState => _renderedState;

    /// <summary>最近一次编译的诊断。</summary>
    public IReadOnlyList<RoslynScriptDiagnostic> Diagnostics => _session?.Diagnostics ?? Array.Empty<RoslynScriptDiagnostic>();

    /// <summary>代码编辑器。</summary>
    public RoslynScriptEditorControl Editor => _editor;

    /// <summary>把输入焦点放进代码区。</summary>
    public bool FocusEditor()
    {
        var focused = _editor.Focus();
        if (focused) _focusPending = false;
        return focused;
    }

    /// <summary>编译当前编辑快照并刷新错误标记；编辑期间返回的旧结果只作为过期诊断显示。</summary>
    public async Task<RoslynScriptCompilationResult?> CompileAsync(CancellationToken cancellationToken = default)
    {
        var session = _session;
        if (session is null) return null;
        _compile.IsEnabled = false;
        try
        {
            var result = await session.CompileAsync(_editor.ScriptService, cancellationToken);
            _editor.ShowDiagnostics(session.DiagnosticsAreStale ? Array.Empty<RoslynScriptDiagnostic>() : result.Diagnostics);
            return result;
        }
        finally
        {
            UpdateView();
        }
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_binding || _session is null) return;
        _session.SetSource(_editor.ScriptText);
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) UpdateView();
        else Dispatcher.BeginInvoke(new Action(UpdateView));
    }

    private void UpdateView()
    {
        var session = _session;
        var state = session?.State ?? WorkflowScriptCompilationState.NotCompiled;
        _status.Text = session?.GetStatusText() ?? "尚未绑定脚本";
        _status.ToolTip = _status.Text;
        _compile.IsEnabled = session is not null && state != WorkflowScriptCompilationState.Compiling;
        var (stateText, stateKind) = state switch
        {
            WorkflowScriptCompilationState.Succeeded => ("编译通过", StatusKind.Success),
            WorkflowScriptCompilationState.Failed => ("编译失败", StatusKind.Error),
            WorkflowScriptCompilationState.Compiling => ("正在编译", StatusKind.Info),
            WorkflowScriptCompilationState.ModifiedAfterCompilation => ("已修改，需重新编译", StatusKind.Warning),
            _ => ("未编译", StatusKind.Neutral)
        };
        _state.Content = stateText;
        _state.Kind = stateKind;

        var diagnostics = session?.Diagnostics ?? Array.Empty<RoslynScriptDiagnostic>();
        var stale = session?.DiagnosticsAreStale == true;
        if (!ReferenceEquals(_renderedDiagnostics, diagnostics) || _renderedStale != stale)
        {
            _diagnostics.Items.Clear();
            if (diagnostics.Count > 0 && stale)
                _diagnostics.Items.Add(new ListBoxItem { Content = Ui.Caption("代码已修改，以下是上次编译的诊断（位置可能已变）"), IsEnabled = false });
            foreach (var diagnostic in diagnostics)
            {
                var text = Ui.Text(WorkflowCSharpScriptEditorModel.FormatDiagnostic(diagnostic));
                text.Fore(diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error ? ModernKeys.Error : ModernKeys.Warning);
                _diagnostics.Items.Add(new ListBoxItem { Content = text, Tag = diagnostic, ToolTip = "双击跳到该行" });
            }
            _diagnostics.Visibility = _diagnostics.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _renderedDiagnostics = diagnostics;
            _renderedStale = stale;
        }
        _renderedState = state;
    }

    private void RevealSelectedDiagnostic(bool focus = true)
    {
        if ((_diagnostics.SelectedItem as ListBoxItem)?.Tag is not RoslynScriptDiagnostic diagnostic || diagnostic.Start < 0) return;
        if (_session?.DiagnosticsAreStale == true)
        {
            if (diagnostic.Line > 0) _editor.GoToLine(diagnostic.Line);
        }
        else _editor.Select(diagnostic.Start, Math.Max(1, diagnostic.Length));
        if (focus) _editor.Focus();
    }

    private async Task ShowCompletionsAsync()
    {
        var source = _editor.ScriptText;
        var caret = _editor.CaretOffset;
        var items = await _editor.GetCompletionsAsync();
        if (!string.Equals(source, _editor.ScriptText, StringComparison.Ordinal) || caret != _editor.CaretOffset) return;
        _editor.Focus();
        _editor.ShowCompletionItems(items);
    }

    private void ManageUsings()
    {
        if (_session is null) return;
        var window = new CSharpUsingManagerWindow(this, WorkflowCSharpScriptEditorModel.GetUsings(_editor.ScriptText));
        if (window.ShowDialog() == true)
            _editor.Replace(0, _editor.TextLength, WorkflowCSharpScriptEditorModel.SetUsings(_editor.ScriptText, window.Namespaces));
    }

    private void ManageReferences()
    {
        var session = _session;
        if (session is null || Ui.WindowOf(this) is not { } owner) return;
        var window = new RoslynScriptReferenceManagerWindow(owner, session.ReferencePaths);
        if (window.ShowDialog() != true) return;
        session.SetReferencePaths(window.ReferencePaths);
        _editor.ScriptEnvironment = WorkflowCSharpScriptEditorModel.CreateEnvironment(session.ReferencePaths);
        _editor.ShowDiagnostics(Array.Empty<RoslynScriptDiagnostic>());
        _editor.ScheduleHighlight();
    }

    private void ShowContext()
    {
        var text = new TextBox
        {
            Text = string.Join(Environment.NewLine, WorkflowCSharpScriptEditorModel.ContextApi),
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        text.Styled("Modern.CodeBox");
        new WorkflowDialogWindow(this, "脚本上下文", text, 640, 420, acceptText: null).ShowDialog();
    }

    private void QueueInitialFocus()
    {
        if (!_focusPending || !IsVisible) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_focusPending && IsVisible) FocusEditor();
        }), DispatcherPriority.Input);
    }
}

/// <summary>以列表方式添加、删除和整理 C# using 命名空间。</summary>
internal sealed class CSharpUsingManagerWindow : WorkflowDialogWindow
{
    private static readonly string[] CommonNamespaces =
    {
        "System", "System.Collections.Generic", "System.Diagnostics", "System.Globalization", "System.IO",
        "System.Linq", "System.Net.Http", "System.Text", "System.Text.Json", "System.Threading",
        "System.Threading.Tasks", "ScriptEngine", "DP.WorkFlow"
    };

    private static readonly string[] DefaultNamespaces = { "System", "System.Collections.Generic", "System.Linq", "System.Threading", "System.Threading.Tasks" };

    private readonly ListBox _imports = new() { SelectionMode = SelectionMode.Extended };
    private readonly ComboBox _input = new() { IsEditable = true, IsTextSearchEnabled = true };
    private readonly InfoBar _error = new() { Kind = StatusKind.Warning, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };

    /// <summary>用已有 using 集合创建窗口。</summary>
    public CSharpUsingManagerWindow(DependencyObject? owner, IEnumerable<string> namespaces)
        : base(owner, "using 管理", new DockPanel(), 520, 480)
    {
        Guard.NotNull(namespaces);
        foreach (var item in CommonNamespaces) _input.Items.Add(item);
        Replace(namespaces);
        var body = (DockPanel)((Border)Content).Child;
        var add = Ui.Primary("添加", "plus", AddInput);
        var inputRow = new DockPanel();
        add.Margin = new Thickness(8, 0, 0, 0);
        inputRow.Children.Add(add.Dock(Dock.Right));
        inputRow.Children.Add(_input);
        Modern.SetPlaceholder(_input, "命名空间，例如 System.Text");
        var tools = Ui.Row(8,
            Ui.Button("删除选中", "delete", RemoveSelected),
            Ui.Button("排序去重", "filter", () => Replace(Namespaces)),
            Ui.Button("加入常用", "plus", () => Replace(Namespaces.Concat(DefaultNamespaces))));
        tools.Margin = new Thickness(0, 8, 0, 0);
        // 操作说明放在悬停提示里，不在界面上另加小字。
        _input.ToolTip = "回车添加";
        _imports.ToolTip = "选中后按 Delete 或双击删除";
        _imports.Margin = new Thickness(0, 8, 0, 8);
        body.Children.Add(inputRow.Dock(Dock.Top));
        body.Children.Add(_error.Dock(Dock.Top));
        body.Children.Add(tools.Dock(Dock.Bottom));
        body.Children.Add(_imports);
        _input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            AddInput();
            e.Handled = true;
        };
        _imports.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Delete) return;
            RemoveSelected();
            e.Handled = true;
        };
        _imports.MouseDoubleClick += (_, _) => RemoveSelected();
        Loaded += (_, _) => _input.Focus();
    }

    /// <summary>整理后的命名空间。</summary>
    public IReadOnlyList<string> Namespaces => _imports.Items.Cast<string>()
        .Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray();

    private void AddInput()
    {
        var value = Normalize(_input.Text);
        if (!IsValidNamespace(value))
        {
            _error.Message = "请输入有效的命名空间，例如 System.Text。";
            _error.Visibility = Visibility.Visible;
            return;
        }
        _error.Visibility = Visibility.Collapsed;
        Replace(Namespaces.Append(value));
        _imports.SelectedItem = value;
        _imports.ScrollIntoView(value);
        _input.Text = string.Empty;
        _input.Focus();
    }

    private void RemoveSelected()
    {
        foreach (var item in _imports.SelectedItems.Cast<object>().ToArray()) _imports.Items.Remove(item);
    }

    private void Replace(IEnumerable<string> items)
    {
        var selected = _imports.SelectedItem as string;
        _imports.Items.Clear();
        foreach (var item in items.Select(Normalize).Where(IsValidNamespace).Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal))
            _imports.Items.Add(item);
        if (selected is not null) _imports.SelectedItem = selected;
    }

    private static string Normalize(string? value)
    {
        var result = value?.Trim() ?? string.Empty;
        if (result.StartsWith("global using ", StringComparison.Ordinal)) result = result.Substring(13);
        else if (result.StartsWith("using ", StringComparison.Ordinal)) result = result.Substring(6);
        return result.Trim().TrimEnd(';').Trim();
    }

    private static bool IsValidNamespace(string value) => value.Length > 0 && value.Split('.').All(segment =>
        segment.Length > 0 && (char.IsLetter(segment[0]) || segment[0] == '_')
        && segment.Skip(1).All(character => char.IsLetterOrDigit(character) || character == '_'));
}
