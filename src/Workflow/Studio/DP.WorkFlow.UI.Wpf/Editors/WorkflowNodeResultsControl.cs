using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 节点输出页：上面是可勾选的输出端口（取消勾选的端口在画布上隐藏），中间一行运行状态，下面是“名称 / 值”表格
/// （外置数据成员和最近一次输出）；运行中值原地更新，不重建表格；右键可复制值。
/// </summary>
public sealed class WorkflowNodeResultsControl : DockPanel
{
    private readonly WorkflowNodeResultPageModel _model;
    private readonly WrapPanel _ports = new() { Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock _state = Ui.Muted(wrap: true);
    private readonly DataGrid _grid = Ui.Table(("名称", nameof(ResultRow.Name), "auto"), ("值", nameof(ResultRow.Value), "*"));
    private readonly ObservableCollection<ResultRow> _rows = new();
    private string _signature = string.Empty;
    private string _portsKey = string.Empty;
    private bool _syncing;

    /// <summary>创建输出页。</summary>
    /// <param name="model">节点输出模型。</param>
    public WorkflowNodeResultsControl(WorkflowNodeResultPageModel model)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _state.Margin = new Thickness(2, 0, 2, 8);
        Children.Add(_ports.Dock(Dock.Top));
        Children.Add(_state.Dock(Dock.Top));
        _grid.ItemsSource = _rows;
        var menu = new ContextMenu();
        menu.Items.Add(Ui.MenuItem("复制值", () => { if (_grid.SelectedItem is ResultRow row) Clipboard.SetText(row.Value ?? string.Empty); }, "copy"));
        menu.Items.Add(Ui.MenuItem("复制全部", () => Clipboard.SetText(string.Join(Environment.NewLine, _rows.Select(row => row.Name + "\t" + row.Value))), "copy"));
        _grid.ContextMenu = menu;
        Children.Add(_grid);
        Loaded += (_, _) => { _model.Changed += OnModelChanged; RefreshItems(); };
        Unloaded += (_, _) => _model.Changed -= OnModelChanged;
        RefreshItems();
    }

    private void OnModelChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) RefreshItems();
        else Dispatcher.BeginInvoke(new Action(RefreshItems));
    }

    private void RefreshItems()
    {
        _syncing = true;
        try
        {
            RefreshPorts();
            var items = _model.GetItems();
            var states = items.Where(item => item.Category == WorkflowNodeResultPageModel.StateCategory).ToArray();
            _state.Text = string.Join("    ", states.Select(item => item.Name == "状态" ? item.Value : $"{item.Name}：{item.Value}"));
            _state.Visibility = states.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            var rows = _model.GetMembers().Select(member => (Name: member.DisplayName, member.Value))
                .Concat(items.Where(item => item.Category != WorkflowNodeResultPageModel.StateCategory).Select(item => (item.Name, item.Value)))
                .ToArray();
            var signature = string.Join("|", rows.Select(row => row.Name));
            if (signature != _signature)
            {
                _signature = signature;
                _rows.Clear();
                foreach (var row in rows) _rows.Add(new ResultRow(row.Name, row.Value));
            }
            else
                for (var index = 0; index < rows.Length; index++)
                    _rows[index].Value = rows[index].Value;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RefreshPorts()
    {
        var ports = _model.GetOutputPorts();
        var key = string.Join(",", ports.Select(item => item.Port.Key));
        if (key != _portsKey)
        {
            _portsKey = key;
            _ports.Children.Clear();
            _ports.Visibility = ports.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (ports.Count > 0)
            {
                var title = Ui.Bold("输出端口");
                title.Margin = new Thickness(2, 4, 12, 4);
                _ports.Children.Add(title);
            }
            foreach (var (port, _) in ports)
            {
                var check = new CheckBox { Content = WorkflowPorts.GetDisplayName(port.Key), Tag = port.Key, Margin = new Thickness(0, 4, 14, 4) };
                var portKey = port.Key;
                check.Click += (_, _) =>
                {
                    if (_syncing) return;
                    if (!_model.SetOutputPortVisible(portKey, check.IsChecked == true)) Dispatcher.BeginInvoke(new Action(RefreshItems));
                };
                check.ToolTip = "取消勾选后该输出端口在画布上隐藏（已连线的端口不能隐藏）。";
                _ports.Children.Add(check);
            }
        }
        foreach (var check in _ports.Children.OfType<CheckBox>())
            check.IsChecked = ports.FirstOrDefault(item => item.Port.Key == (string?)check.Tag).Visible;
    }

    private sealed class ResultRow(string name, string? value) : INotifyPropertyChanged
    {
        private string? _value = value;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Name { get; } = name;

        public string? Value
        {
            get => _value;
            set
            {
                if (_value == value) return;
                _value = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        }
    }
}
