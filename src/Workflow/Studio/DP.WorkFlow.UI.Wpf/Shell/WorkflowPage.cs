using System.Windows;
using System.Windows.Controls;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// Workflow 页面的基类（运行、提示、日志、流程库）：显示时刷新一次，之后按统一刷新时钟每秒刷新（<see cref="AutoRefresh"/>）；
/// 宿主可以随时调用 <see cref="RefreshPage"/> 告诉页面当前能否操作。
/// </summary>
public class WorkflowPage : UserControl
{
    private const int RefreshIntervalMilliseconds = 1000;
    private DateTime _lastRefresh = DateTime.MinValue;
    private bool _canOperate = true;

    /// <summary>创建页面。</summary>
    public WorkflowPage()
    {
        WorkflowWpfTheme.EnsureResources();
        Padding = new Thickness(0);
        WorkflowRefreshClock.Subscribe(this, OnClock);
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded) RefreshPage(_canOperate, true); };
        Loaded += (_, _) => RefreshPage(_canOperate, true);
        WorkflowWpfTheme.Changed += (_, _) => { if (IsLoaded) RefreshPage(_canOperate, true); };
    }

    /// <summary>是否每秒自动刷新；宿主自己控制刷新节奏时设为 false。</summary>
    public bool AutoRefresh { get; set; } = true;

    /// <summary>最近一次刷新时宿主给的“能否操作”。</summary>
    public bool CanOperate => _canOperate;

    /// <summary>刷新页面。</summary>
    /// <param name="canOperate">当前用户能否操作（没权限或运行锁定时为 false，按钮置灰）。</param>
    /// <param name="force">是否强制全部重建（否则只在内容变化时更新）。</param>
    public void RefreshPage(bool canOperate, bool force)
    {
        _canOperate = canOperate;
        _lastRefresh = DateTime.UtcNow;
        OnRefresh(canOperate, force);
    }

    /// <summary>子类在这里更新内容。</summary>
    /// <param name="canOperate">能否操作。</param>
    /// <param name="force">是否强制。</param>
    protected virtual void OnRefresh(bool canOperate, bool force)
    {
    }

    /// <summary>在页面的状态行显示一条操作提示。</summary>
    /// <param name="message">提示。</param>
    public virtual void ShowMessage(string message)
    {
    }

    /// <summary>卡片：标题、副标题、右上角工具。</summary>
    /// <param name="title">标题。</param>
    /// <param name="subtitle">副标题。</param>
    /// <param name="body">内容。</param>
    /// <param name="tools">右上角工具。</param>
    public static Card Section(string title, string? subtitle, UIElement body, object? tools = null) => Ui.Card(title, body, subtitle, tools);

    private void OnClock()
    {
        if (!AutoRefresh || (DateTime.UtcNow - _lastRefresh).TotalMilliseconds < RefreshIntervalMilliseconds) return;
        RefreshPage(_canOperate, false);
    }
}
