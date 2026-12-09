using System.Windows;
using System.Windows.Threading;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 界面统一刷新时钟：一个界面定时器，间隔为 <see cref="WorkflowUiRefresh.FrameIntervalMilliseconds"/>，
/// 每帧只叫正在显示（已加载、可见、所在窗口没最小化）的订阅者。画布运行时重画、页面定时刷新都用它，
/// 不各自开定时器。
/// </summary>
/// <remarks>只在界面线程使用。</remarks>
public static class WorkflowRefreshClock
{
    private static readonly List<Subscription> Subscriptions = new();
    private static DispatcherTimer? _timer;
    private static bool _settingsHooked;
    private static volatile bool _intervalDirty;

    /// <summary>当前订阅数（测试用）。</summary>
    public static int SubscriberCount => Subscriptions.Count;

    /// <summary>
    /// 订阅每帧回调：元素加载后开始、卸载后暂停（重新加载后恢复）；释放返回值彻底取消。
    /// </summary>
    /// <param name="owner">所属元素；不显示时不回调。</param>
    /// <param name="onFrame">每帧要做的事。</param>
    public static IDisposable Subscribe(FrameworkElement owner, Action onFrame)
    {
        Guard.NotNull(owner);
        Guard.NotNull(onFrame);
        var subscription = new Subscription(owner, onFrame);
        Subscriptions.Add(subscription);
        EnsureTimer();
        return subscription;
    }

    /// <summary>元素是否正在显示。</summary>
    /// <param name="element">元素。</param>
    public static bool IsShowing(FrameworkElement element)
    {
        Guard.NotNull(element);
        if (!element.IsLoaded || !element.IsVisible) return false;
        var window = Window.GetWindow(element);
        return window is null || window.WindowState != WindowState.Minimized;
    }

    private static void EnsureTimer()
    {
        if (!_settingsHooked)
        {
            _settingsHooked = true;
            WorkflowUiRefresh.Changed += (_, _) => _intervalDirty = true;
        }
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(WorkflowUiRefresh.FrameIntervalMilliseconds) };
            _timer.Tick += OnTick;
        }
        if (!_timer.IsEnabled) _timer.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (_intervalDirty && _timer is not null)
        {
            _intervalDirty = false;
            _timer.Interval = TimeSpan.FromMilliseconds(WorkflowUiRefresh.FrameIntervalMilliseconds);
        }
        foreach (var subscription in Subscriptions.ToArray())
        {
            if (subscription.Removed || !IsShowing(subscription.Owner)) continue;
            subscription.OnFrame();
        }
        if (Subscriptions.Count == 0) _timer?.Stop();
    }

    private sealed class Subscription(FrameworkElement owner, Action onFrame) : IDisposable
    {
        public FrameworkElement Owner { get; } = owner;

        public Action OnFrame { get; } = onFrame;

        public bool Removed { get; private set; }

        public void Dispose()
        {
            if (Removed) return;
            Removed = true;
            Subscriptions.Remove(this);
            if (Subscriptions.Count == 0) _timer?.Stop();
        }
    }
}
