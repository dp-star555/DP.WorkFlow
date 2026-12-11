using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DP.WorkFlow.Samples.Cases;
using DP.WorkFlow.UI.Wpf;
using ModernUI.Wpf;

namespace DP.WorkFlow.Samples.TestBench;

/// <summary>
/// <c>--screenshot 目录</c>：启动后自动截图再退出，CI 用来核对界面（主题是否加载、案例面板、案例流程布局、节点窗口）。
/// 依次：主界面；打开并运行 2D-08 后的主界面；检查结果页；阈值节点的节点窗口；宽屏下的案例面板（DP.Foundation 页面的样子）。
/// 出错写 error.txt，退出码 1；3 分钟没截完退出码 2。
/// </summary>
internal static class TestBenchScreenshots
{
    public static async Task CaptureAsync(Window window, WorkflowStudioControl studio, VisionCaseBenchPanel panel, Func<VisionCaseBenchPanel> createPanel, string directory)
    {
        Directory.CreateDirectory(directory);
        var watchdog = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        watchdog.Tick += (_, _) => { File.WriteAllText(Path.Combine(directory, "error.txt"), "截图超时"); Environment.Exit(2); };
        watchdog.Start();
        try
        {
            await Settle(window, 2000);
            Save(window, Path.Combine(directory, "01-main.png"));

            await panel.OpenCaseAsync("2D-08");
            panel.SelectCase("2D-08");
            await panel.RunAsync("2D-08");
            await Settle(window, 1500);
            Save(window, Path.Combine(directory, "02-case-2D-08.png"));
            panel.ShowTab(1);
            await Settle(window, 500);
            Save(window, Path.Combine(directory, "03-checks.png"));

            var node = studio.Session?.Document.Nodes.Select(n => n.Node).FirstOrDefault(n => n.NodeType == "Vision.ThresholdRegion")
                ?? throw new InvalidOperationException("案例 2D-08 里没有阈值节点。");
            var editorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            editorTimer.Tick += (_, _) =>
            {
                editorTimer.Stop();
                var editor = Application.Current.Windows.OfType<WorkflowNodeEditorWindow>().FirstOrDefault();
                if (editor is null) return;
                Save(editor, Path.Combine(directory, "04-node-window.png"));
                editor.Close();
            };
            editorTimer.Start();
            studio.OpenNodeEditor(node);

            var wide = new ModernWindow { Title = "视觉验证（宽屏）", Width = 1440, Height = 900, Content = createPanel(), WindowStartupLocation = WindowStartupLocation.CenterScreen };
            wide.Show();
            await Settle(wide, 1500);
            Save(wide, Path.Combine(directory, "05-panel-wide.png"));
            wide.Close();
            Environment.Exit(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "error.txt"), error.ToString());
            Environment.Exit(1);
        }
    }

    private static async Task Settle(Window window, int milliseconds)
    {
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await Task.Delay(milliseconds);
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ContextIdle);
    }

    private static void Save(Window window, string path)
    {
        var width = (int)Math.Ceiling(window.ActualWidth);
        var height = (int)Math.Ceiling(window.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
