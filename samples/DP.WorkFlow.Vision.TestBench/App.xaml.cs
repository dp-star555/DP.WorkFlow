using System.Windows;
using DP.WorkFlow.UI;
using DP.WorkFlow.UI.Wpf;

namespace DP.WorkFlow.Samples.TestBench;

/// <summary>视觉验证平台（独立版）。参数 <c>--screenshot 目录</c>：自动截几张界面图后退出（CI 用来核对界面）。</summary>
public partial class App : Application
{
    /// <summary>截图目录；为空时正常运行。</summary>
    public static string? ScreenshotDirectory { get; private set; }

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        var index = Array.FindIndex(e.Args, a => string.Equals(a, "--screenshot", StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && index + 1 < e.Args.Length) ScreenshotDirectory = e.Args[index + 1];
        WorkflowWpfTheme.Use(Resources, WorkflowThemePalette.Blue);
        base.OnStartup(e);
    }
}
