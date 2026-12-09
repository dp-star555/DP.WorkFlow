using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DP.Vision.Algorithms;
using Microsoft.Win32;

namespace DP.WorkFlow.Samples.TestBench;

/// <summary>左侧面板：示例流程、用自己的数据新建测试流程、已加载的算法。</summary>
internal sealed class TestBenchPanel : ScrollViewer
{
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
    private static readonly Brush Warning = new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C));

    /// <summary>请求新建并放好节点的流程。</summary>
    public event EventHandler<TestBenchDemo>? OpenRequested;

    public TestBenchPanel(IReadOnlyList<TestBenchDemo> demos, string dataRoot, VisionAlgorithmCatalog algorithms, IReadOnlyList<string> problems)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var stack = new StackPanel { Margin = new Thickness(10) };
        Content = stack;

        stack.Children.Add(Text("点一个示例会新建对应的流程；运行后双击节点看参数、图像页、点云页和结果表格。", muted: true));
        foreach (var group in demos.GroupBy(d => d.Group))
        {
            stack.Children.Add(Header(group.Key));
            foreach (var demo in group) stack.Children.Add(DemoButton(demo));
        }

        stack.Children.Add(Header("用自己的数据"));
        stack.Children.Add(Text("新建只含读取节点的流程，再从工具箱拖算子进来。", muted: true));
        stack.Children.Add(Action("图片…", () => Pick("图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.pgm;*.ppm|所有文件|*.*", TestBenchDemos.Image)));
        stack.Children.Add(Action("图片文件夹（逐张读取）…", PickImageFolder));
        stack.Children.Add(Action("高度图 / 深度图 TIFF…", () => Pick("深度图|*.tif;*.tiff|所有文件|*.*", TestBenchDemos.HeightMap)));
        stack.Children.Add(Action("点云 PLY / PCD / XYZ…", () => Pick("点云文件|*.ply;*.pcd;*.xyz;*.txt;*.csv;*.asc;*.pts|所有文件|*.*", TestBenchDemos.PointCloud)));

        stack.Children.Add(Header("示例数据"));
        stack.Children.Add(Text(dataRoot, muted: true));
        stack.Children.Add(Action("打开示例数据文件夹", () =>
        {
            if (Directory.Exists(dataRoot)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dataRoot + "\"") { UseShellExecute = true });
        }));

        stack.Children.Add(Header("已加载的算法"));
        foreach (var engine in algorithms.Implementations.GroupBy(i => i.Engine).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            stack.Children.Add(Text($"{engine.Key}：{engine.Count()} 个实现"));
        if (!algorithms.Implementations.Any(i => i.Engine.IndexOf("halcon", StringComparison.OrdinalIgnoreCase) >= 0))
            stack.Children.Add(Text("HALCON：未加载（装了 HALCON 并设置 HALCONROOT 后重新编译即可带上）。", muted: true));
        stack.Children.Add(Text("每个节点用哪个实现，在节点参数的“算法实现”里选；详情见“文件 → 插件与算法”。", muted: true));

        if (problems.Count > 0)
        {
            stack.Children.Add(Header("启动问题"));
            foreach (var problem in problems) stack.Children.Add(Text(problem, brush: Warning));
        }
    }

    private void Open(TestBenchDemo demo) => OpenRequested?.Invoke(this, demo);

    private void Pick(string filter, Func<string, TestBenchDemo> create)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Open(create(dialog.FileName));
    }

    private void PickImageFolder()
    {
        var dialog = new OpenFolderDialog { Title = "选择图片文件夹" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Open(TestBenchDemos.ImageFolder(dialog.FolderName));
    }

    private Button DemoButton(TestBenchDemo demo)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = demo.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = demo.Description, Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var button = new Button
        {
            Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6), Background = Brushes.Transparent, ToolTip = "新建流程：" + demo.Title
        };
        button.Click += (_, _) => Open(demo);
        return button;
    }

    private static Button Action(string text, System.Action click)
    {
        var button = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 6) };
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock Header(string text) =>
        new() { Text = text, FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 6) };

    private static TextBlock Text(string text, bool muted = false, Brush? brush = null) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = brush ?? (muted ? Muted : Brushes.Black), Margin = new Thickness(0, 0, 0, 6) };
}
