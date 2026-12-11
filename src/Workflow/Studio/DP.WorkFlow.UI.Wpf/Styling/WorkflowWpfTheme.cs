using System.Windows;
using System.Windows.Media;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// 工作台主题（WPF）：页面和弹窗的颜色、字号、控件样式全部取 ModernUI.Wpf 的资源（<c>Modern.*</c>），
/// 画布这类自绘部分取由当前 ModernUI 主题推导出的 <see cref="WorkflowThemePalette"/> 和 <see cref="WorkflowCanvasPalette"/>。
/// 挂进操作台时由操作台调用 <see cref="ModernTheme.Apply"/> 换主题，这里跟着 <see cref="ModernTheme.Changed"/> 更新，不需要另配颜色。
/// 单独使用（示例、测试）时调用 <see cref="Use(ResourceDictionary, WorkflowThemePalette)"/> 套用一套内置主题。
/// </summary>
/// <remarks>只在界面线程使用。</remarks>
public static class WorkflowWpfTheme
{
    private static WorkflowThemePalette _palette = FromModern(ModernTheme.Current);
    private static WorkflowCanvasPalette _canvas = WorkflowCanvasPalette.From(_palette);
    private static readonly Dictionary<WorkflowColor, SolidColorBrush> Brushes = new();

    static WorkflowWpfTheme() => ModernTheme.Changed += (_, _) => Refresh();

    /// <summary>主题切换后触发（界面线程）。画布等自绘部分据此重画。</summary>
    public static event EventHandler? Changed;

    /// <summary>当前调色板（由 ModernUI 当前主题推导）。</summary>
    public static WorkflowThemePalette Palette => _palette;

    /// <summary>当前画布配色。</summary>
    public static WorkflowCanvasPalette Canvas => _canvas;

    /// <summary>工作区是否为深色。</summary>
    public static bool IsDark => _palette.IsDark;

    /// <summary>
    /// 套用一套内置主题：写进 <paramref name="resources"/>（一般是 <c>Application.Current.Resources</c>，
    /// 其中应已合并 <c>pack://application:,,,/ModernUI.Wpf;component/Themes/Modern.xaml</c>）。
    /// </summary>
    /// <param name="resources">要写入颜色资源的字典。</param>
    /// <param name="palette">主题。</param>
    public static void Use(ResourceDictionary resources, WorkflowThemePalette palette)
    {
        Guard.NotNull(resources);
        Guard.NotNull(palette);
        ModernTheme.Apply(resources, ToModern(palette));
    }

    /// <summary>ModernUI.Wpf 控件样式字典。</summary>
    public static readonly Uri ModernStylesUri = new("pack://application:,,,/ModernUI.Wpf;component/Themes/Modern.xaml");

    /// <summary>
    /// 确保界面资源可用。操作台启动时会合并 <see cref="ModernStylesUri"/> 并套用主题；单独使用工作台控件的宿主（示例、测试、
    /// 没有合并资源的程序）由工作台和节点窗口在创建时调用本方法：缺控件样式就把样式字典合并进 <c>Application.Current.Resources</c>，
    /// 缺颜色就套用 ModernUI 当前主题（默认浅色专业蓝）。宿主已经配好时什么也不做，不会覆盖宿主的主题。
    /// 没有这些资源时窗口背景是黑的、按钮和输入框是系统原生样式。
    /// </summary>
    /// <returns>补了资源时返回 true。</returns>
    public static bool EnsureResources()
    {
        if (Application.Current is not { } application) return false;
        var changed = false;
        if (application.TryFindResource("Modern.ButtonBase") is null)
        {
            application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = ModernStylesUri });
            changed = true;
        }
        if (application.TryFindResource(ModernKeys.Background) is null)
        {
            ModernTheme.Apply(application.Resources, ModernTheme.Current);
            changed = true;
        }
        return changed;
    }

    /// <summary>调色板颜色转 WPF 颜色。</summary>
    /// <param name="color">调色板颜色。</param>
    public static Color ToColor(WorkflowColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    /// <summary>调色板颜色对应的冻结画刷（缓存）。</summary>
    /// <param name="color">调色板颜色。</param>
    public static SolidColorBrush Brush(WorkflowColor color)
    {
        if (Brushes.TryGetValue(color, out var brush)) return brush;
        brush = new SolidColorBrush(ToColor(color));
        brush.Freeze();
        if (Brushes.Count > 512) Brushes.Clear();
        Brushes[color] = brush;
        return brush;
    }

    /// <summary>ModernUI 主题转成 Workflow 调色板（颜色角色一一对应）。</summary>
    /// <param name="p">ModernUI 主题。</param>
    public static WorkflowThemePalette FromModern(ModernPalette p)
    {
        Guard.NotNull(p);
        static WorkflowColor C(Color c) => new(c.R, c.G, c.B, c.A);
        var match = WorkflowThemePalette.BuiltIn.FirstOrDefault(item => SameColors(item, p));
        if (match is not null) return match;
        return new WorkflowThemePalette("modern", "当前主题", "Current theme", p.Dark, (int)Math.Round(p.Radius), new WorkflowThemeColors(
            C(p.Background), C(p.Surface), C(p.SurfaceAlt), C(p.Navigation), C(p.NavigationText), C(p.NavigationActive), C(p.NavigationSelected),
            C(p.Text), C(p.TextMuted), C(p.Line), C(p.Accent), C(p.AccentSoft), C(p.Success), C(p.SuccessSurface),
            C(p.Warning), C(p.WarningSurface), C(p.Error), C(p.ErrorSurface)));
    }

    /// <summary>Workflow 调色板转成 ModernUI 主题。</summary>
    /// <param name="palette">调色板。</param>
    public static ModernPalette ToModern(WorkflowThemePalette palette)
    {
        Guard.NotNull(palette);
        var c = palette.Colors;
        return new ModernPalette
        {
            Dark = palette.IsDark,
            Radius = palette.Radius,
            Background = ToColor(c.Background),
            Surface = ToColor(c.Surface),
            SurfaceAlt = ToColor(c.SurfaceAlt),
            Navigation = ToColor(c.Navigation),
            NavigationText = ToColor(c.NavigationText),
            NavigationActive = ToColor(c.NavigationActive),
            NavigationSelected = ToColor(c.NavigationSelected),
            Text = ToColor(c.Text),
            TextMuted = ToColor(c.TextMuted),
            Line = ToColor(c.Line),
            Accent = ToColor(c.Accent),
            AccentSoft = ToColor(c.AccentSoft),
            Success = ToColor(c.Success),
            SuccessSurface = ToColor(c.SuccessSurface),
            Warning = ToColor(c.Warning),
            WarningSurface = ToColor(c.WarningSurface),
            Error = ToColor(c.Error),
            ErrorSurface = ToColor(c.ErrorSurface)
        };
    }

    private static bool SameColors(WorkflowThemePalette palette, ModernPalette p)
    {
        var c = palette.Colors;
        return palette.IsDark == p.Dark && ToColor(c.Background) == p.Background && ToColor(c.Surface) == p.Surface
            && ToColor(c.Text) == p.Text && ToColor(c.Accent) == p.Accent && ToColor(c.Line) == p.Line;
    }

    private static void Refresh()
    {
        _palette = FromModern(ModernTheme.Current);
        _canvas = WorkflowCanvasPalette.From(_palette);
        Brushes.Clear();
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
