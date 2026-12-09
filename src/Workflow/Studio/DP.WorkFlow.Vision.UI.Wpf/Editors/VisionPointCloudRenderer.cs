using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DP.Vision;
using DP.Vision.WPF;
using DP.WorkFlow.UI;
using DP.WorkFlow.UI.Wpf;

namespace DP.WorkFlow.Vision.UI.Wpf;

/// <summary>点云查看页的 WPF 渲染器：DP.Vision 的软件 Z 缓冲点云视图（左键旋转、右键/中键平移、滚轮缩放、双击复位）。</summary>
public sealed class VisionPointCloudRenderer : IWorkflowWpfNodeEditorPageRenderer
{
    /// <inheritdoc/>
    public string RendererKey => VisionPointCloudPageProvider.RendererKey;
    /// <inheritdoc/>
    public Type ModelType => typeof(VisionPointCloudPageModel);
    /// <inheritdoc/>
    public FrameworkElement CreateElement(WorkflowNodeEditorPageDescriptor page) => page.Model is VisionPointCloudPageModel model
        ? new VisionPointCloudControl(model) : throw new ArgumentException("Invalid point cloud page model.", nameof(page));
}

internal sealed class VisionPointCloudControl : DockPanel, IDisposable
{
    private static readonly (string Text, EPointCloudColoring Coloring)[] Colorings =
        { ("按高度着色", EPointCloudColoring.Height), ("按强度着色", EPointCloudColoring.Intensity), ("原色(RGB)", EPointCloudColoring.Rgb), ("单色", EPointCloudColoring.Solid) };

    private readonly VisionPointCloudPageModel _model;
    private readonly PointCloudViewControl _view = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 4) };
    private readonly TextBlock _hover = new() { Margin = new Thickness(6, 0, 6, 4) };
    private readonly ComboBox _coloring = new() { MinWidth = 110, Height = 30, Margin = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "着色方式" };
    private readonly ComboBox _pointSize = new() { MinWidth = 70, Height = 30, Margin = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "点大小（像素）" };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _disposed;
    private WorkflowPointCloudScene? _appliedScene;

    internal VisionPointCloudControl(VisionPointCloudPageModel model)
    {
        _model = model;
        var toolbar = new ToolBar { Padding = new Thickness(4, 3, 4, 3) };
        toolbar.Items.Add(Button("俯视", "俯视全览（双击视图同样复位）", () => _view.ResetView()));
        toolbar.Items.Add(Button("斜视", "等轴测视角", () => _view.SetIsometricView()));
        toolbar.Items.Add(Button("侧视", "从 -Y 方向看过去", () => _view.SetSideView()));
        toolbar.Items.Add(new Separator());
        _coloring.ItemsSource = Colorings.Select(c => c.Text).ToArray();
        _coloring.SelectedIndex = 0;
        _coloring.SelectionChanged += (_, _) => ApplyOptions();
        toolbar.Items.Add(_coloring);
        _pointSize.ItemsSource = new[] { "1 px", "2 px", "3 px", "4 px" };
        _pointSize.SelectedIndex = 1;
        _pointSize.SelectionChanged += (_, _) => ApplyOptions();
        toolbar.Items.Add(_pointSize);
        SetDock(toolbar, Dock.Top);
        Children.Add(toolbar);
        var footer = new StackPanel();
        footer.Children.Add(_status);
        footer.Children.Add(_hover);
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);
        Children.Add(_view);

        _view.HoveredPointChanged += (_, index) => _hover.Text = index is int i && _view.Cloud is { } cloud && i < cloud.Count
            ? string.Format(CultureInfo.InvariantCulture, "点 {0}：X {1:G6}  Y {2:G6}  Z {3:G6} {4}", i, cloud[i].X, cloud[i].Y, cloud[i].Z, cloud.Unit) : "";
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); if (!_disposed) _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    private static Button Button(string text, string tip, Action click)
    {
        var button = new Button { Content = text, ToolTip = tip, Height = 30, Margin = new Thickness(2), Padding = new Thickness(8, 0, 8, 0) };
        button.Click += (_, _) => click();
        return button;
    }

    private void ApplyOptions()
    {
        var coloring = Colorings[Math.Max(0, _coloring.SelectedIndex)].Coloring;
        var cloud = _view.Cloud;
        // 没有对应属性的点云退回按高度着色，避免整片单色看不出东西。
        if (coloring == EPointCloudColoring.Intensity && cloud is { HasIntensities: false } || coloring == EPointCloudColoring.Rgb && cloud is { HasColors: false })
            coloring = EPointCloudColoring.Height;
        _view.Options = new PointCloudRenderOptions { Coloring = coloring, PointSize = Math.Max(0, _pointSize.SelectedIndex) + 1, Focus = _model.Scene?.Focus };
    }

    private void Refresh()
    {
        if (_disposed) return;
        if (!_model.Refresh()) { if (_model.IsLoading) _status.Text = _model.Status; return; }
        var scene = _model.Scene;
        _view.Cloud = scene?.Cloud.Cloud;
        _view.Overlays = scene?.Overlays ?? Array.Empty<PointCloudOverlay>();
        // 节点建议的着色（例如聚类、匹配结果按 RGB 区分）只在换了场景时套用一次，之后用户可以自己切换。
        if (!ReferenceEquals(scene, _appliedScene))
        {
            _appliedScene = scene;
            if (scene?.Coloring is EPointCloudColoring suggested)
            {
                int index = Array.FindIndex(Colorings, c => c.Coloring == suggested);
                if (index >= 0 && index != _coloring.SelectedIndex) _coloring.SelectedIndex = index;
            }
        }
        ApplyOptions();
        _status.Text = _model.Status;
        _hover.Text = "";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _view.Cloud = null;
        _view.Overlays = Array.Empty<PointCloudOverlay>();
    }
}
