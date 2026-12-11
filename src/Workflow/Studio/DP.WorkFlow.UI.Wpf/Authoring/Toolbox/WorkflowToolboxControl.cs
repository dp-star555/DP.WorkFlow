using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 工具箱：按分类（“a/b” 多级）列出可加入画布的节点类型，带图标、说明和搜索（名称、类型、分类、说明都能搜）。
/// 拖到画布加入节点（拖到连线上时插入到线中间）；双击或回车在画布中央加入。
/// </summary>
public sealed class WorkflowToolboxControl : DockPanel
{
    private readonly TextBox _search = Ui.Search("搜索节点", double.NaN);
    private readonly TreeView _tree = new() { BorderThickness = new Thickness(0) };
    private readonly EmptyState _empty = new() { Icon = "search", Title = "没有匹配的节点", Visibility = Visibility.Collapsed };
    private WorkflowDesignerSession? _session;
    private WorkflowToolboxItem? _dragItem;
    private Point _dragStart;

    /// <summary>创建工具箱。</summary>
    public WorkflowToolboxControl()
    {
        _search.Margin = new Thickness(0, 0, 0, 8);
        Children.Add(_search.Dock(Dock.Top));
        var body = new Grid();
        body.Children.Add(_tree);
        body.Children.Add(_empty);
        Children.Add(body);
        _tree.Style = CompactTreeStyle.Value;
        _tree.Resources[typeof(TreeViewItem)] = CompactItemStyle.Value;
        _tree.Background = Brushes.Transparent;
        _search.TextChanged += (_, _) => RebuildTree();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down) { FirstItem(_tree.Items)?.Focus(); e.Handled = true; }
            else if (e.Key == Key.Enter && FirstItem(_tree.Items)?.Tag is WorkflowToolboxItem item) { NodeTypeActivated?.Invoke(this, item); e.Handled = true; }
            else if (e.Key == Key.Escape) _search.Clear();
        };
        _tree.MouseDoubleClick += (_, e) =>
        {
            if ((_tree.SelectedItem as TreeViewItem)?.Tag is WorkflowToolboxItem item && e.ChangedButton == MouseButton.Left)
            {
                NodeTypeActivated?.Invoke(this, item);
                e.Handled = true;
            }
        };
        _tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (_tree.SelectedItem as TreeViewItem)?.Tag is WorkflowToolboxItem item)
            {
                NodeTypeActivated?.Invoke(this, item);
                e.Handled = true;
            }
        };
        _tree.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragItem = ContainerAt(e.OriginalSource as DependencyObject)?.Tag as WorkflowToolboxItem;
            _dragStart = e.GetPosition(_tree);
        };
        _tree.PreviewMouseMove += (_, e) =>
        {
            if (_dragItem is not { } item || e.LeftButton != MouseButtonState.Pressed)
            {
                _dragItem = null;
                return;
            }
            var position = e.GetPosition(_tree);
            if (Math.Abs(position.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(position.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragItem = null;
            DragDrop.DoDragDrop(_tree, new DataObject(typeof(WorkflowToolboxItem), item), DragDropEffects.Copy);
        };
        _tree.PreviewMouseLeftButtonUp += (_, _) => _dragItem = null;
        WorkflowWpfTheme.Changed += (_, _) => RebuildTree();
    }

    /// <summary>画布会话（节点类型从它的目录读取）。</summary>
    public WorkflowDesignerSession? Session
    {
        get => _session;
        set
        {
            _session = value;
            RebuildTree();
        }
    }

    /// <summary>搜索框。</summary>
    public TextBox SearchBox => _search;

    /// <summary>双击或回车选中一个节点类型时发生。</summary>
    public event EventHandler<WorkflowToolboxItem>? NodeTypeActivated;

    private static TreeViewItem? FirstItem(ItemCollection items)
    {
        foreach (TreeViewItem item in items)
        {
            if (item.Tag is WorkflowToolboxItem) return item;
            if (FirstItem(item.Items) is { } nested) return nested;
        }
        return null;
    }

    private static TreeViewItem? ContainerAt(DependencyObject? source)
    {
        while (source is not null and not TreeViewItem)
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        return source as TreeViewItem;
    }

    private void RebuildTree()
    {
        _tree.Items.Clear();
        var filter = _search.Text.Trim();
        var count = 0;
        if (_session is not null)
            foreach (var item in _session.GetToolboxItems().Where(item => Matches(item, filter)))
            {
                AddItem(item);
                count++;
            }
        _empty.Visibility = count == 0 && filter.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool Matches(WorkflowToolboxItem item, string filter) =>
        filter.Length == 0 || new[] { item.DisplayName, item.NodeType, item.Category, item.Description }
            .Any(text => text?.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);

    private void AddItem(WorkflowToolboxItem item)
    {
        var segments = Polyfill.SplitTrimmed(string.IsNullOrWhiteSpace(item.Category) ? "未分类" : item.Category, '/');
        var items = _tree.Items;
        foreach (var segment in segments)
        {
            var category = items.OfType<TreeViewItem>().FirstOrDefault(node => node.Tag is string text && text == segment);
            if (category is null)
            {
                var header = Ui.Caption(segment);
                header.FontWeight = FontWeights.SemiBold;
                category = new TreeViewItem { Header = header, Tag = segment, IsExpanded = true, Focusable = false };
                items.Add(category);
            }
            items = category.Items;
        }
        var icon = new Image { Width = 16, Height = 16, Source = IconImage(item.ResolveIcon()), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        // DockPanel 让名称占满剩余宽度，窄窗口里末尾显示省略号（完整名称和说明在提示里）。
        var row = new DockPanel { LastChildFill = true };
        row.Children.Add(icon.Dock(Dock.Left));
        row.Children.Add(Ui.Text(item.DisplayName));
        items.Add(new TreeViewItem
        {
            Header = row,
            Tag = item,
            ToolTip = string.IsNullOrWhiteSpace(item.Description) ? item.NodeType : item.Description + Environment.NewLine + item.NodeType
        });
    }

    // 工具箱专用的紧凑树样式：每级只缩进 12 像素、没有横向滚动（名称用省略号），窄窗口里也能看全层级。
    // 通用主题的树缩进较大，工具箱有三四级分类时叶子会被挤到右边。
    private static Style Parse(string xaml) => (Style)XamlReader.Parse(xaml.Replace("XMLNS",
        "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'"));

    private static readonly Lazy<Style> CompactTreeStyle = new(() => Parse("""
        <Style TargetType="TreeView" XMLNS>
          <Setter Property="BorderThickness" Value="0" />
          <Setter Property="Background" Value="Transparent" />
          <Setter Property="Foreground" Value="{DynamicResource Modern.Text}" />
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="TreeView">
                <ScrollViewer Focusable="False" CanContentScroll="False" HorizontalScrollBarVisibility="Disabled" VerticalScrollBarVisibility="Auto" Padding="0,0,4,0">
                  <ItemsPresenter />
                </ScrollViewer>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """));

    private static readonly Lazy<Style> CompactItemStyle = new(() => Parse("""
        <Style TargetType="TreeViewItem" XMLNS>
          <Setter Property="IsExpanded" Value="True" />
          <Setter Property="FocusVisualStyle" Value="{x:Null}" />
          <Setter Property="Foreground" Value="{DynamicResource Modern.Text}" />
          <Setter Property="HorizontalContentAlignment" Value="Stretch" />
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="TreeViewItem">
                <StackPanel>
                  <Border x:Name="Row" Background="Transparent" CornerRadius="4" Padding="2,4">
                    <DockPanel>
                      <ToggleButton x:Name="Expander" Style="{x:Null}" DockPanel.Dock="Left" Width="14" Height="14" MinWidth="0" MinHeight="0" Margin="0" Padding="0" Focusable="False" Cursor="Hand"
                                    IsChecked="{Binding IsExpanded, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                        <ToggleButton.Template>
                          <ControlTemplate TargetType="ToggleButton">
                            <Border Background="Transparent">
                              <Path x:Name="Chevron" Data="M 3,1 L 7,5 L 3,9" Width="10" Height="10" Stroke="{DynamicResource Modern.TextMuted}" StrokeThickness="1.4"
                                    HorizontalAlignment="Center" VerticalAlignment="Center" />
                            </Border>
                            <ControlTemplate.Triggers>
                              <Trigger Property="IsChecked" Value="True">
                                <Setter TargetName="Chevron" Property="Data" Value="M 1,3 L 5,7 L 9,3" />
                              </Trigger>
                            </ControlTemplate.Triggers>
                          </ControlTemplate>
                        </ToggleButton.Template>
                      </ToggleButton>
                      <ContentPresenter x:Name="PART_Header" ContentSource="Header" VerticalAlignment="Center" Margin="4,0,2,0" />
                    </DockPanel>
                  </Border>
                  <ItemsPresenter x:Name="ItemsHost" Margin="12,0,0,0" />
                </StackPanel>
                <ControlTemplate.Triggers>
                  <Trigger Property="HasItems" Value="False">
                    <Setter TargetName="Expander" Property="Visibility" Value="Collapsed" />
                  </Trigger>
                  <Trigger Property="IsExpanded" Value="False">
                    <Setter TargetName="ItemsHost" Property="Visibility" Value="Collapsed" />
                  </Trigger>
                  <Trigger SourceName="Row" Property="IsMouseOver" Value="True">
                    <Setter TargetName="Row" Property="Background" Value="{DynamicResource Modern.Hover}" />
                  </Trigger>
                  <Trigger Property="IsSelected" Value="True">
                    <Setter TargetName="Row" Property="Background" Value="{DynamicResource Modern.AccentSoft}" />
                    <Setter Property="Foreground" Value="{DynamicResource Modern.Accent}" />
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """));

    private static ImageSource IconImage(WorkflowNodeIcon icon)
    {
        var bounds = new WorkflowDesignerRect(1, 1, 22, 22);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
            context.DrawGeometry(null, WorkflowDesignerControl.IconPen(WorkflowWpfTheme.Canvas.Icon, bounds.Width), WorkflowDesignerControl.IconGeometry(icon, bounds));
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
