using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ModernUI.Wpf;

namespace DP.WorkFlow.UI.Wpf;

/// <summary>
/// WPF 工作流画布：节点、端口、连线、展开的子流程、诊断与提示角标、概览图都用 <see cref="DrawingContext"/> 自绘，
/// 颜色取当前主题推导出的 <see cref="WorkflowCanvasPalette"/>，换主题立即重画。
/// 交互：拖动节点、框选、平移（中键 / 右键）、滚轮缩放、拖出连线、换端口边、拖拐点和线段、拖动连线标签、
/// 工具箱拖入（落在连线上时插入）、复制粘贴、撤销重做；只读时只能浏览和选中。
/// </summary>
public sealed class WorkflowDesignerControl : FrameworkElement
{
    // _root 是宿主给的画布会话；_session 是当前操作的会话：点进某个展开区后就是那个展开区的子会话，绘制时临时切换到各层。
    private WorkflowDesignerSession? _root;
    private WorkflowDesignerSession? _session;
    private WorkflowDesignerSession? _hoverSession;
    private string _diagnosticPath = "$";
    private WorkflowDesignerSession? _paintActive;
    private WorkflowNodeDragOperation? _nodeDrag;
    private WorkflowConnectionModel? _dragConnection;
    private WorkflowConnectionModel? _dragLabelConnection;
    private double _dragLabelOrigin;
    private int _dragWaypointIndex = -1;
    private WorkflowPoint _dragWaypointOrigin;
    private WorkflowPoint[] _segmentOriginalWaypoints = Array.Empty<WorkflowPoint>();
    private WorkflowPoint[] _segmentWorkingWaypoints = Array.Empty<WorkflowPoint>();
    private int _segmentFirstWaypointIndex = -1;
    private int _segmentSecondWaypointIndex = -1;
    private bool _segmentIsHorizontal;
    private WorkflowConnectionModel? _segmentConnection;
    private WorkflowPoint _dragStartCanvas;
    private Point _marqueeStart;
    private Point _marqueeCurrent;
    private bool _marqueeAdditive;
    private Point _panStart;
    private WorkflowPoint _panOrigin;
    private bool _panMoved;
    private MouseButton _panButton;
    private WorkflowPortHit? _connectionStart;
    private WorkflowPortSide? _portDropSide;
    private Point _pointer;
    private string? _hoverNodeId;
    private long _shownNoticeVersion = -1;
    private Rect? _canvasNoticeBounds;
    private IReadOnlyList<WorkflowDiagnosticItem> _diagnostics = Array.Empty<WorkflowDiagnosticItem>();
    private Dictionary<string, List<WorkflowDiagnosticItem>> _nodeDiagnostics = new(StringComparer.Ordinal);
    private List<WorkflowDiagnosticItem> _canvasDiagnostics = new();
    private Rect? _canvasDiagnosticBounds;
    private readonly ToolTip _diagnosticTip = new() { Placement = PlacementMode.Relative, MaxWidth = 520 };
    private string? _diagnosticTipText;
    private InteractionMode _mode;
    private WorkflowDesignerRect? _overviewAnchorViewport;
    private double _overviewAnchorZoom;
    private Size _overviewAnchorSize;
    private Typeface _typeface = new("Microsoft YaHei UI");
    private Typeface _boldTypeface = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private Popup? _noticePopup;

    /// <summary>创建画布。</summary>
    public WorkflowDesignerControl()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        AllowDrop = true;
        SnapsToDevicePixels = false;
        _diagnosticTip.PlacementTarget = this;
        WorkflowRefreshClock.Subscribe(this, () =>
        {
            if (_root?.RuntimeSnapshot?.ExecutionState is E_WorkflowExecutionState.Running
                || (_root is not null && _root.NoticeVersion != _shownNoticeVersion))
                InvalidateVisual();
        });
        Loaded += (_, _) => { WorkflowWpfTheme.Changed += OnThemeChanged; UpdateTypeface(); };
        Unloaded += (_, _) => WorkflowWpfTheme.Changed -= OnThemeChanged;
    }

    private static WorkflowCanvasPalette Colors => WorkflowWpfTheme.Canvas;

    /// <summary>获取或设置画布会话。</summary>
    public WorkflowDesignerSession? Session
    {
        get => _root;
        set
        {
            if (ReferenceEquals(_root, value)) return;
            if (_root is not null) _root.Changed -= OnSessionChanged;
            CancelInteraction();
            _overviewAnchorViewport = null;
            var activeChanged = !ReferenceEquals(_session, value);
            _root = _session = value;
            _hoverSession = null;
            if (_root is not null)
            {
                _root.EnableExpansion();
                _root.ResetExpansionCache();
                _root.Changed += OnSessionChanged;
            }
            GroupDiagnostics();
            InvalidateVisual();
            if (activeChanged) ActiveSessionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 只读：只能平移、缩放、选中、展开和看提示，不能拖动、连线、删除、粘贴、拖入节点，双击也不打开节点编辑。运行页的画布用它。
    /// </summary>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// 当前画布的诊断结果：有错误的节点边框标红并在左上角带红色角标（只有警告时为警告色），
    /// 悬停节点显示原因；不属于本画布节点的问题显示在画布左上角的胶囊里。
    /// </summary>
    public IReadOnlyList<WorkflowDiagnosticItem> Diagnostics
    {
        get => _diagnostics;
        set
        {
            _diagnostics = value ?? Array.Empty<WorkflowDiagnosticItem>();
            GroupDiagnostics();
            _diagnosticTipText = null;
            InvalidateVisual();
        }
    }

    /// <summary>当前是否因节点超出可视区域而显示右上角概览图。</summary>
    public bool IsOverviewMapVisible => TryCreateOverviewMapLayout(out _);

    /// <summary>
    /// 当前操作的会话：点在展开区里时是那个展开区的子会话，否则是 <see cref="Session"/>。
    /// 检查器、节点编辑窗口跟着它走，这样展开区里的节点也能直接看和改。
    /// </summary>
    public WorkflowDesignerSession? ActiveSession => _session;

    /// <summary>当前操作会话所在流程的入口节点：展开区为子文档的入口；根画布为空（由宿主决定）。</summary>
    public string? ActiveEntryNodeId => _session is { Owner: not null } child ? EntryOf(child.Document) : null;

    /// <summary>双击节点时发生，由宿主打开节点编辑。</summary>
    public event EventHandler<IWorkflowNodeModel>? NodeEditRequested;

    /// <summary>交互失败（例如不能建立的连线）时发生。</summary>
    public event EventHandler<string>? InteractionError;

    /// <summary><see cref="ActiveSession"/> 变化时发生。</summary>
    public event EventHandler? ActiveSessionChanged;

    /// <summary>把视口移到让节点居中（保持缩放）；节点在展开区里时按所在层定位。</summary>
    /// <param name="session">节点所在会话。</param>
    /// <param name="nodeId">节点标识。</param>
    public void RevealNode(WorkflowDesignerSession session, string nodeId)
    {
        Guard.NotNull(session);
        if (_root is null || session.Document.Nodes.FirstOrDefault(node => node.Node.Id == nodeId) is not { } node) return;
        var rect = WorkflowDesignerGeometry.GetNodeScreenRect(session, node);
        _root.SetViewport(_root.Zoom, _root.PanX + ActualWidth / 2 - (rect.X + rect.Width / 2), _root.PanY + ActualHeight / 2 - (rect.Y + rect.Height / 2));
        Activate(session);
        session.SelectNode(nodeId);
    }

    private static string? EntryOf(WorkflowDocument document) =>
        !string.IsNullOrWhiteSpace(document.EntryNodeId) ? document.EntryNodeId
        : document.Nodes.Where(node => node.Node.NodeType == "Start").Select(node => node.Node.Id).FirstOrDefault();

    private void GroupDiagnostics()
    {
        var ids = new HashSet<string>(_root?.Document.Nodes.Select(node => node.Node.Id) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        _nodeDiagnostics = new Dictionary<string, List<WorkflowDiagnosticItem>>(StringComparer.Ordinal);
        _canvasDiagnostics = new List<WorkflowDiagnosticItem>();
        foreach (var item in _diagnostics)
        {
            if (item.NodeId is { } id)
            {
                var key = DiagnosticKey(item.PlanPath, id);
                if (!_nodeDiagnostics.TryGetValue(key, out var list)) _nodeDiagnostics[key] = list = new List<WorkflowDiagnosticItem>();
                list.Add(item);
            }
            if (item.PlanPath != "$" || item.NodeId is null || !ids.Contains(item.NodeId)) _canvasDiagnostics.Add(item);
        }
    }

    private static string DiagnosticKey(string path, string nodeId) => path + "\n" + nodeId;

    private List<WorkflowDiagnosticItem>? NodeDiagnostics(string nodeId) =>
        _nodeDiagnostics.TryGetValue(DiagnosticKey(_diagnosticPath, nodeId), out var list) ? list : null;

    private bool HasDiagnosticError(string nodeId) =>
        NodeDiagnostics(nodeId)?.Any(item => item.Severity == WorkflowValidationSeverity.Error) == true;

    private void Activate(WorkflowDesignerSession session)
    {
        if (ReferenceEquals(_session, session)) return;
        foreach (var other in _root!.SelfAndExpandedSessions())
            if (!ReferenceEquals(other, session) && (other.SelectedNodeIds.Count > 0 || other.SelectedConnection is not null))
                other.SelectNodes(Array.Empty<string>());
        _session = session;
        InvalidateVisual();
        ActiveSessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private WorkflowDesignerSession SessionAt(double x, double y)
    {
        var session = _root!;
        while (true)
        {
            WorkflowDesignerSession? inner = null;
            for (var i = session.Document.Nodes.Count - 1; i >= 0 && inner is null; i--)
            {
                var id = session.Document.Nodes[i].Node.Id;
                if (session.GetExpandedContentRect(id) is { } content && ScreenRect(session, content).Contains(x, y))
                    inner = session.GetExpandedSession(id);
            }
            if (inner is null) return session;
            session = inner;
        }
    }

    private static WorkflowDesignerRect ScreenRect(WorkflowDesignerSession session, WorkflowDesignerRect canvas) => new(
        canvas.X * session.Zoom + session.PanX, canvas.Y * session.Zoom + session.PanY, canvas.Width * session.Zoom, canvas.Height * session.Zoom);

    private string DiagnosticPathOf(WorkflowDesignerSession session) =>
        ReferenceEquals(session, _root) || session.Owner is null || session.OwnerNodeId is null
            ? "$"
            : DiagnosticPathOf(session.Owner) + "/" + Uri.EscapeDataString(session.OwnerNodeId);

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        UpdateTypeface();
        InvalidateVisual();
    }

    private void UpdateTypeface()
    {
        var family = TryFindResource(ModernKeys.FontFamily) as FontFamily ?? new FontFamily("Microsoft YaHei UI");
        _typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _boldTypeface = new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    }

    // ===== 绘制 =====

    /// <inheritdoc />
    protected override void OnRender(DrawingContext context)
    {
        DrawGrid(context);
        if (_root is null) return;
        var active = _session;
        _paintActive = active;
        try
        {
            _session = _root;
            _diagnosticPath = "$";
            DrawCanvasContent(context);
            _shownNoticeVersion = _root.NoticeVersion;
            _session = active;
            DrawPendingConnection(context);
            DrawMarquee(context);
            _session = _root;
            DrawOverviewMap(context);
            DrawCanvasNotices(context);
            DrawCanvasDiagnostics(context);
        }
        finally
        {
            _session = active;
            _diagnosticPath = "$";
        }
    }

    private void DrawCanvasContent(DrawingContext context)
    {
        DrawConnections(context);
        foreach (var node in _session!.Document.Nodes)
            DrawNode(context, node);
        DrawExpandToggles(context);
        DrawNoticeBadges(context);
        DrawDiagnosticBadges(context);
    }

    private void DrawExpandedContent(DrawingContext context, WorkflowCanvasNode node, Rect frame)
    {
        var parent = _session!;
        if (parent.GetExpandedSession(node.Node.Id) is not { } child) return;
        var path = _diagnosticPath;
        var inner = frame;
        inner.Inflate(-1, -1);
        if (inner.IsEmpty) return;
        context.PushClip(new RectangleGeometry(inner));
        try
        {
            _session = child;
            _diagnosticPath = path + "/" + Uri.EscapeDataString(node.Node.Id);
            DrawCanvasContent(context);
        }
        finally
        {
            _session = parent;
            _diagnosticPath = path;
            context.Pop();
        }
    }

    private void DrawExpandToggles(DrawingContext context)
    {
        var session = _session!;
        foreach (var node in session.Document.Nodes)
        {
            if (!WorkflowDesignerSession.CanExpand(node)) continue;
            var bounds = ToRect(WorkflowDesignerGeometry.ExpandToggleBounds(
                WorkflowDesignerGeometry.GetNodeScreenRect(session, node), node.Height * session.Zoom, session.Zoom));
            var expanded = session.IsExpanded(node.Node.Id);
            var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            context.DrawEllipse(Brush(expanded ? Colors.Selected : Colors.NodeBody),
                Pen(expanded ? Colors.Canvas : Colors.NodeBorder, Math.Max(1, 1.5 * session.Zoom)), center, bounds.Width / 2, bounds.Height / 2);
            var color = expanded ? Colors.Selected.ReadableOn() : Colors.Icon;
            var w = bounds.Width * 0.22;
            var h = bounds.Height * 0.12 * (expanded ? -1 : 1);
            context.DrawGeometry(null, RoundPen(color, Math.Max(1.2, 1.8 * session.Zoom)),
                Polyline(new Point(center.X - w, center.Y - h), new Point(center.X, center.Y + h), new Point(center.X + w, center.Y - h)));
        }
    }

    private void DrawGrid(DrawingContext context)
    {
        var size = new Rect(0, 0, ActualWidth, ActualHeight);
        context.DrawRectangle(Brush(Colors.Canvas), null, size);
        if (_root is null) return;
        var (minor, major) = WorkflowDesignerGeometry.GridLineSpacing(_root.Zoom);
        var spacing = minor > 0 ? minor : major;
        if (spacing < 2) return;
        // 点阵用平铺画刷：一个格子一个点，随平移偏移；缩小时按 2 的幂合并（由几何给出间距），点不会挤成一片。
        var radius = Math.Max(0.75, Math.Min(1.25, _root.Zoom));
        var tile = new DrawingGroup();
        using (var tileContext = tile.Open())
        {
            tileContext.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, spacing, spacing));
            tileContext.DrawEllipse(Brush(Colors.GridMajor), null, new Point(0, 0), radius, radius);
            tileContext.DrawEllipse(Brush(Colors.GridMajor), null, new Point(spacing, 0), radius, radius);
            tileContext.DrawEllipse(Brush(Colors.GridMajor), null, new Point(0, spacing), radius, radius);
            tileContext.DrawEllipse(Brush(Colors.GridMajor), null, new Point(spacing, spacing), radius, radius);
        }
        var brush = new DrawingBrush(tile)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(PositiveModulo(_root.PanX, spacing), PositiveModulo(_root.PanY, spacing), spacing, spacing),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, spacing, spacing),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        };
        brush.Freeze();
        context.DrawRectangle(brush, null, size);
    }

    private static double PositiveModulo(double value, double modulus) => (value % modulus + modulus) % modulus;

    private void DrawConnections(DrawingContext context)
    {
        var session = _session!;
        foreach (var connection in session.Document.Connections)
        {
            var source = WorkflowDesignerInteraction.FindPortPoint(session, connection.FromNodeId, connection.FromPort, WorkflowPortDirection.Output, connection.FromSide);
            var target = WorkflowDesignerInteraction.FindPortPoint(session, connection.ToNodeId, connection.ToPort, WorkflowPortDirection.Input, connection.ToSide);
            if (!source.HasValue || !target.HasValue) continue;
            var selected = ReferenceEquals(session.SelectedConnection, connection);
            var color = selected ? Colors.Selected : connection.Enabled ? Colors.Connection : Colors.DisabledConnection;
            var pen = new Pen(Brush(color), selected ? 2.5 : 1.5) { LineJoin = PenLineJoin.Round };
            if (!connection.Enabled) pen.DashStyle = DashStyles.Dash;
            pen.Freeze();
            var points = WorkflowDesignerInteraction.GetConnectionPath(session, connection, source.Value, target.Value)
                .Select(point => new Point(point.X, point.Y)).ToArray();
            context.DrawGeometry(null, pen, Polyline(points));
            DrawInsetArrow(context, Brush(color), points, session.Zoom);
            DrawConnectionLabel(context, connection);
            if (selected) DrawWaypointHandles(context, connection);
        }
    }

    private void DrawNode(DrawingContext context, WorkflowCanvasNode item)
    {
        var session = _session!;
        var zoom = session.Zoom;
        var rect = WorkflowDesignerGeometry.GetNodeScreenRect(session, item);
        var selected = session.SelectedNodeIds.Contains(item.Node.Id);
        var expanded = session.IsExpanded(item.Node.Id);
        var frame = ToRect(rect);
        var radius = WorkflowDesignerGeometry.NodeCornerRadius(zoom);
        if (expanded)
        {
            var dash = new Pen(Brush(selected ? Colors.Selected : Colors.NodeBorder), Math.Max(1, 1.5 * Math.Min(1.5, zoom))) { DashStyle = DashStyles.Dash };
            dash.Freeze();
            context.DrawRoundedRectangle(Brush(Colors.NodeHeader.WithAlpha(70)), dash, frame, radius, radius);
            rect = rect with { Height = Math.Min(rect.Height, item.Height * zoom) };
        }
        var bounds = ToRect(rect);
        var state = session.GetNodeVisualState(item.Node.Id);
        if (state is not (WorkflowNodeVisualState.Running or WorkflowNodeVisualState.Paused) && HasDiagnosticError(item.Node.Id))
            state = WorkflowNodeVisualState.Failed;
        var style = Colors.GetNodeStyle(state, selected);
        if (style.Glow.A > 0)
        {
            var glow = Math.Max(1, WorkflowDesignerPalette.GlowWidth * zoom);
            var glowRect = bounds;
            glowRect.Inflate(glow / 2, glow / 2);
            context.DrawRoundedRectangle(null, Pen(style.Glow, glow), glowRect, radius + glow / 2, radius + glow / 2);
        }
        var outline = new RectangleGeometry(bounds, radius, radius);
        context.DrawGeometry(Brush(Colors.NodeBody), null, outline);
        var rows = WorkflowDesignerGeometry.GetNodeRows(session, item);
        var headerHeight = Math.Min(rect.Height, WorkflowDesignerGeometry.HeaderHeight * zoom);
        context.PushClip(outline);
        context.DrawRectangle(Brush(Colors.NodeHeader), null, new Rect(bounds.X, bounds.Y, bounds.Width, headerHeight));
        context.Pop();
        if (rows.Count > 0)
        {
            var headerBottom = rect.Y + WorkflowDesignerGeometry.HeaderHeight * zoom;
            context.DrawLine(Pen(Colors.RowSeparator, 1), new Point(rect.X + 1, headerBottom), new Point(rect.X + rect.Width - 1, headerBottom));
        }
        context.DrawGeometry(null, Pen(style.Border, WorkflowDesignerGeometry.NodeBorderWidth(zoom, style.BorderWidth)), outline);

        var orderText = WorkflowDesignerInteraction.GetRuntimeOrderText(session, item);
        var durationText = WorkflowDesignerInteraction.GetRuntimeDurationText(session, item);
        var verdictText = WorkflowDesignerInteraction.GetRuntimeVerdictText(session, item);
        var detailSize = Math.Max(3, WorkflowDesignerGeometry.DetailFontPixels * zoom);
        var layout = WorkflowDesignerGeometry.CalculateNodeHeaderLayout(
            rect, zoom, MeasureWidth(orderText, detailSize), MeasureWidth(WorkflowDesignerInteraction.GetRuntimeDetailText(session, item), detailSize), session.RuntimeSnapshot is not null);
        var indicator = ToRect(layout.IndicatorBounds);
        context.DrawEllipse(Brush(style.Indicator), null, new Point(indicator.X + indicator.Width / 2, indicator.Y + indicator.Height / 2), indicator.Width / 2, indicator.Height / 2);
        DrawIcon(context, session.GetNodeIcon(item.Node), layout.IconBounds, Colors.Icon);
        DrawTextIn(context, item.Node.Title, ToRect(layout.TitleBounds), layout.TitleFontSize, Colors.Title, TextAlignment.Left);
        if (!string.IsNullOrEmpty(orderText) && layout.OrderBounds.Width > 0)
        {
            var badge = ToRect(layout.OrderBounds);
            context.DrawRoundedRectangle(Brush(style.BadgeBackground), null, badge, badge.Height / 2, badge.Height / 2);
            DrawTextIn(context, orderText!, badge, detailSize, style.BadgeText, TextAlignment.Center);
        }
        if (!string.IsNullOrEmpty(durationText) && layout.DurationBounds.Width > 0)
            DrawTextIn(context, durationText!, ToRect(layout.DurationBounds), detailSize, Colors.Duration, TextAlignment.Right);
        // 判定（OK 绿 / NG 红）画在耗时左边，同一块区域左对齐。
        if (verdictText is not null && layout.DurationBounds.Width > 0)
            DrawTextIn(context, verdictText, ToRect(layout.DurationBounds), detailSize, WorkflowDesignerInteraction.VerdictColor(verdictText), TextAlignment.Left, bold: true);

        var emphasized = _hoverNodeId == item.Node.Id && ReferenceEquals(_hoverSession, session)
            || _mode is InteractionMode.Connect or InteractionMode.MovePort && ReferenceEquals(_paintActive, session);
        DrawPorts(context, item, WorkflowPortDirection.Input, emphasized);
        DrawPorts(context, item, WorkflowPortDirection.Output, emphasized);
        DrawConnectionOverrideEndpoints(context, item, WorkflowPortDirection.Input);
        DrawConnectionOverrideEndpoints(context, item, WorkflowPortDirection.Output);
        DrawConnectionInputTargets(context, item);
        if (selected) DrawPortSideTargets(context, item, frame);
        if (expanded) DrawExpandedContent(context, item, frame);
    }

    /// <summary>以线框描边绘制 24×24 视图框的矢量图标，缩放到目标区域。</summary>
    internal static void DrawIcon(DrawingContext context, WorkflowNodeIcon icon, WorkflowDesignerRect bounds, WorkflowColor color)
    {
        if (bounds.Width < 4) return;
        context.DrawGeometry(null, IconPen(color, bounds.Width), IconGeometry(icon, bounds));
    }

    /// <summary>把节点图标转成 WPF 几何，缩放到目标区域。</summary>
    internal static Geometry IconGeometry(WorkflowNodeIcon icon, WorkflowDesignerRect bounds)
    {
        var scale = bounds.Width / WorkflowNodeIcon.ViewBox;
        Point Map(WorkflowPoint point) => new(bounds.X + point.X * scale, bounds.Y + point.Y * scale);
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            foreach (var item in icon.Figures)
            {
                figure.BeginFigure(Map(item.Start), false, item.Closed);
                if (item.Segments.Count == 0) figure.LineTo(Map(item.Start), true, true);
                foreach (var segment in item.Segments)
                {
                    if (segment.IsCubic) figure.BezierTo(Map(segment.Control1), Map(segment.Control2), Map(segment.End), true, true);
                    else figure.LineTo(Map(segment.End), true, true);
                }
            }
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>图标描边画笔：圆头圆角，线宽随图标尺寸等比。</summary>
    internal static Pen IconPen(WorkflowColor color, double size) =>
        RoundPen(color, Math.Max(1, WorkflowNodeIcon.StrokeWidth * size / WorkflowNodeIcon.ViewBox));

    private void DrawNoticeBadges(DrawingContext context)
    {
        var session = _session!;
        if (session.Notices is null) return;
        foreach (var node in session.Document.Nodes)
        {
            var count = session.GetNodeNotices(node.Node.Id).Count;
            if (count == 0) continue;
            var bounds = ToRect(WorkflowDesignerGeometry.NoticeBadgeBounds(WorkflowDesignerGeometry.GetNodeScreenRect(session, node), session.Zoom, count));
            context.DrawRoundedRectangle(Brush(Colors.Notice), Pen(Colors.Canvas, Math.Max(1.5, 2 * session.Zoom)), bounds, bounds.Height / 2, bounds.Height / 2);
            DrawTextIn(context, WorkflowDesignerGeometry.NoticeBadgeText(count), bounds, Math.Max(9, 11 * session.Zoom), Colors.NoticeText, TextAlignment.Center, bold: true);
        }
    }

    private void DrawDiagnosticBadges(DrawingContext context)
    {
        var session = _session!;
        if (_nodeDiagnostics.Count == 0) return;
        foreach (var node in session.Document.Nodes)
        {
            if (NodeDiagnostics(node.Node.Id) is null) continue;
            var error = HasDiagnosticError(node.Node.Id);
            var bounds = ToRect(WorkflowDesignerGeometry.DiagnosticBadgeBounds(WorkflowDesignerGeometry.GetNodeScreenRect(session, node), session.Zoom));
            var color = error ? Colors.Failed : Colors.Notice;
            context.DrawEllipse(Brush(color), Pen(Colors.Canvas, Math.Max(1.5, 2 * session.Zoom)),
                new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), bounds.Width / 2, bounds.Height / 2);
            DrawTextIn(context, "!", bounds, Math.Max(9, 12 * session.Zoom), color.ReadableOn(), TextAlignment.Center, bold: true);
        }
    }

    private Rect DrawChip(DrawingContext context, string text, WorkflowColor accent, double? right, double top)
    {
        var size = 12.5;
        var textWidth = MeasureWidth(text, size);
        const double dot = 8;
        var width = textWidth + dot + 30;
        const double height = 28;
        var x = right is { } r ? r - width : 12;
        var bounds = new Rect(x, top, width, height);
        context.DrawRoundedRectangle(Brush(Colors.Overlay.WithAlpha(245)), Pen(accent, 1.5), bounds, height / 2, height / 2);
        context.DrawEllipse(Brush(accent), null, new Point(bounds.X + 12 + dot / 2, bounds.Y + height / 2), dot / 2, dot / 2);
        DrawTextIn(context, text, new Rect(bounds.X + 12 + dot + 6, bounds.Y, width - dot - 18, height), size, Colors.OverlayText, TextAlignment.Left);
        return bounds;
    }

    private void DrawCanvasDiagnostics(DrawingContext context)
    {
        _canvasDiagnosticBounds = null;
        if (_canvasDiagnostics.Count == 0) return;
        var error = _canvasDiagnostics.Any(item => item.Severity == WorkflowValidationSeverity.Error);
        var text = $"{(error ? "流程错误" : "流程警告")} {WorkflowDesignerGeometry.NoticeBadgeText(_canvasDiagnostics.Count)}";
        _canvasDiagnosticBounds = DrawChip(context, text, error ? Colors.Failed : Colors.Notice, null, 12);
    }

    private void DrawCanvasNotices(DrawingContext context)
    {
        _canvasNoticeBounds = null;
        if (_root?.Notices is null) return;
        var notices = _root.GetCanvasNotices();
        if (notices.Count == 0) return;
        var top = 12d;
        if (TryCreateOverviewMapLayout(out var overview)) top = overview.MapBounds.Bottom + 8;
        _canvasNoticeBounds = DrawChip(context, $"画布提示 {WorkflowDesignerGeometry.NoticeBadgeText(notices.Count)}", Colors.Notice, ActualWidth - 12, top);
    }

    private void DrawConnectionInputTargets(DrawingContext context, WorkflowCanvasNode node)
    {
        var session = _session!;
        if (_mode != InteractionMode.Connect || _connectionStart?.Port.Direction != WorkflowPortDirection.Output || _connectionStart?.Node == node)
            return;
        var ports = session.GetPorts(node.Node.Id, WorkflowPortDirection.Input);
        if (ports.Count == 0) return;
        var radius = WorkflowDesignerGeometry.PortScreenRadius(session.Zoom, true);
        foreach (var port in ports)
        foreach (var side in Polyfill.GetEnumValues<WorkflowPortSide>())
        {
            var point = WorkflowDesignerGeometry.GetPortScreenPoint(session, node, port, ports, side);
            context.DrawEllipse(Brush(Colors.NodeBody), Pen(Colors.PortHighlight, 1.5), new Point(point.X, point.Y), radius, radius);
        }
    }

    private void DrawPortSideTargets(DrawingContext context, WorkflowCanvasNode node, Rect bounds)
    {
        var session = _session!;
        var active = _mode == InteractionMode.MovePort && _connectionStart?.Node == node ? _portDropSide : null;
        foreach (var side in Polyfill.GetEnumValues<WorkflowPortSide>())
        {
            if (WorkflowDesignerInteraction.HasConnectedEndpointAtSide(session, node, side)) continue;
            var anchor = WorkflowDesignerInteraction.GetSideCenter(
                new WorkflowDesignerRect(bounds.X, bounds.Y, bounds.Width, bounds.Height), side, session.Zoom, WorkflowDesignerGeometry.GetNodeRows(session, node));
            var highlighted = active == side;
            var radius = Math.Max(3, (highlighted ? 6 : 4.5) * session.Zoom);
            context.DrawEllipse(Brush(highlighted ? Colors.Selected : Colors.NodeBody), Pen(highlighted ? Colors.Title : Colors.Port, 1.5),
                new Point(anchor.X, anchor.Y), radius, radius);
        }
    }

    private void DrawPorts(DrawingContext context, WorkflowCanvasNode node, WorkflowPortDirection direction, bool emphasized)
    {
        var session = _session!;
        var ports = session.GetPorts(node.Node.Id, direction);
        var rect = WorkflowDesignerGeometry.GetNodeScreenRect(session, node);
        var labeled = WorkflowDesignerInteraction.ShouldDrawPortLabel(session, node, direction);
        var size = Math.Max(3, WorkflowDesignerGeometry.DetailFontPixels * session.Zoom);
        foreach (var port in ports)
        {
            var side = node.GetPortSide(port);
            var point = WorkflowDesignerGeometry.GetPortScreenPoint(session, node, port, ports);
            var failed = direction == WorkflowPortDirection.Output && port.Key == WorkflowPorts.Failed;
            if (labeled)
            {
                var (bounds, alignment) = WorkflowDesignerGeometry.GetPortLabelBounds(rect, session.Zoom, side, point, ports.Count(item => node.GetPortSide(item) == side));
                if (bounds.Width > 0)
                    DrawTextIn(context, WorkflowPorts.GetDisplayName(port.Key), ToRect(bounds), size, failed ? Colors.FailedPortLabel : Colors.PortLabel,
                        alignment switch { < 0 => TextAlignment.Left, > 0 => TextAlignment.Right, _ => TextAlignment.Center });
            }
            var connected = WorkflowDesignerInteraction.IsPortConnectedAtSide(session, node, port, side);
            if (connected || emphasized)
                DrawPortDot(context, point, failed ? Colors.FailedPort : Colors.Port, connected, emphasized);
        }
    }

    private void DrawPortDot(DrawingContext context, WorkflowPoint point, WorkflowColor color, bool filled, bool emphasized)
    {
        var radius = WorkflowDesignerGeometry.PortScreenRadius(_session?.Zoom ?? 1, emphasized);
        context.DrawEllipse(Brush(filled ? color : Colors.NodeBody), Pen(filled ? Colors.Canvas : color, filled ? 1 : 1.5), new Point(point.X, point.Y), radius, radius);
    }

    private void DrawConnectionOverrideEndpoints(DrawingContext context, WorkflowCanvasNode node, WorkflowPortDirection direction)
    {
        var session = _session!;
        var ports = session.GetPorts(node.Node.Id, direction);
        foreach (var (port, side) in WorkflowDesignerInteraction.GetSideOverrideEndpoints(session, node, direction))
        {
            var target = WorkflowDesignerGeometry.GetPortScreenPoint(session, node, port, ports, side);
            var failed = direction == WorkflowPortDirection.Output && port.Key == WorkflowPorts.Failed;
            DrawPortDot(context, target, failed ? Colors.FailedPort : Colors.Port, true, false);
        }
    }

    private void DrawConnectionLabel(DrawingContext context, WorkflowConnectionModel connection)
    {
        var session = _session!;
        if (!WorkflowDesignerInteraction.ShouldDrawConnectionLabel(session, connection)) return;
        var rect = GetConnectionLabelBounds(session, connection);
        context.DrawRoundedRectangle(Brush(Colors.LabelBackground), Pen(Colors.LabelBorder, 1), rect, rect.Height / 2, rect.Height / 2);
        DrawTextIn(context, WorkflowDesignerInteraction.GetConnectionLabelDisplay(session, connection), rect,
            Math.Max(3, WorkflowDesignerGeometry.DetailFontPixels * session.Zoom),
            connection.Enabled ? Colors.LabelText : Colors.DisabledLabelText, TextAlignment.Center);
    }

    private Rect GetConnectionLabelBounds(WorkflowDesignerSession session, WorkflowConnectionModel connection)
    {
        var center = WorkflowDesignerInteraction.PointAlongPath(WorkflowDesignerInteraction.GetConnectionPath(session, connection), connection.LabelPosition);
        var size = Math.Max(3, WorkflowDesignerGeometry.DetailFontPixels * session.Zoom);
        var text = Format(WorkflowDesignerInteraction.GetConnectionLabelDisplay(session, connection), size);
        var padding = Math.Max(3, 6 * session.Zoom);
        return new Rect(center.X - text.WidthIncludingTrailingWhitespace / 2 - padding, center.Y - text.Height / 2 - 1,
            text.WidthIncludingTrailingWhitespace + padding * 2, text.Height + 2);
    }

    private WorkflowConnectionModel? HitConnectionLabel(double x, double y)
    {
        var session = _session;
        if (session is null) return null;
        return session.Document.Connections.Reverse().FirstOrDefault(connection =>
            WorkflowDesignerInteraction.ShouldDrawConnectionLabel(session, connection)
            && GetConnectionLabelBounds(session, connection).Contains(x, y));
    }

    private void DrawWaypointHandles(DrawingContext context, WorkflowConnectionModel connection)
    {
        var session = _session!;
        foreach (var waypoint in connection.Waypoints)
        {
            var display = session.ToDisplayPoint(waypoint);
            var point = WorkflowDesignerGeometry.CanvasToScreen(session, display.X, display.Y);
            context.DrawRectangle(Brush(Colors.NodeBody), Pen(Colors.Selected, 2), new Rect(point.X - 5, point.Y - 5, 10, 10));
        }
    }

    private static void DrawInsetArrow(DrawingContext context, Brush brush, IReadOnlyList<Point> points, double zoom)
    {
        if (points.Count < 2) return;
        var end = points[points.Count - 1];
        var previous = points[points.Count - 2];
        var dx = end.X - previous.X;
        var dy = end.Y - previous.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        var arrow = WorkflowDesignerGeometry.ConnectionArrow(zoom);
        if (length < arrow.Inset + arrow.Length) return;
        var ux = dx / length;
        var uy = dy / length;
        var tip = new Point(end.X - ux * arrow.Inset, end.Y - uy * arrow.Inset);
        var center = new Point(tip.X - ux * arrow.Length, tip.Y - uy * arrow.Length);
        var px = -uy * arrow.HalfWidth;
        var py = ux * arrow.HalfWidth;
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(tip, true, true);
            figure.LineTo(new Point(center.X + px, center.Y + py), false, false);
            figure.LineTo(new Point(center.X - px, center.Y - py), false, false);
        }
        geometry.Freeze();
        context.DrawGeometry(brush, null, geometry);
    }

    private void DrawMarquee(DrawingContext context)
    {
        if (_mode != InteractionMode.Marquee) return;
        var dash = new Pen(Brush(Colors.Selected), 1) { DashStyle = DashStyles.Dash };
        dash.Freeze();
        context.DrawRectangle(Brush(Colors.Selected.WithAlpha(35)), dash, new Rect(_marqueeStart, _marqueeCurrent));
    }

    private void DrawPendingConnection(DrawingContext context)
    {
        if (!_connectionStart.HasValue || _mode != InteractionMode.Connect) return;
        var pen = new Pen(Brush(Colors.Selected), 2) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        var points = WorkflowDesignerInteraction.BuildOrthogonalPath(_connectionStart.Value.Point, new WorkflowPoint(_pointer.X, _pointer.Y), Array.Empty<WorkflowPoint>());
        context.DrawGeometry(null, pen, Polyline(points.Select(point => new Point(point.X, point.Y)).ToArray()));
    }

    // ===== 概览图 =====

    private void DrawOverviewMap(DrawingContext context)
    {
        if (!TryCreateOverviewMapLayout(out var layout) || _root is null) return;
        context.DrawRoundedRectangle(Brush(Colors.Overlay.WithAlpha(240)), Pen(Colors.OverlayBorder, 1), layout.MapBounds, 6, 6);
        DrawTextIn(context, "概览", new Rect(layout.MapBounds.X + 8, layout.MapBounds.Y + 3, 80, 18), WorkflowDesignerGeometry.DetailFontPixels, Colors.OverlayText, TextAlignment.Left);
        context.PushClip(new RectangleGeometry(layout.ContentBounds));
        var connectionPen = Pen(Colors.Connection, 1);
        foreach (var connection in _root.Document.Connections)
        {
            var path = WorkflowDesignerInteraction.GetConnectionPath(_root, connection);
            if (path.Count < 2) continue;
            context.DrawGeometry(null, connectionPen, Polyline(path.Select(point =>
            {
                var canvas = WorkflowDesignerGeometry.ScreenToCanvas(_root, point.X, point.Y);
                return OverviewPoint(layout, canvas.X, canvas.Y);
            }).ToArray()));
        }
        foreach (var node in _root.Document.Nodes)
        {
            var display = _root.GetNodeDisplayRect(node);
            var topLeft = OverviewPoint(layout, display.X, display.Y);
            context.DrawRectangle(Brush(_root.SelectedNodeIds.Contains(node.Node.Id) ? Colors.Selected : Colors.NodeBorder), null,
                new Rect(topLeft.X, topLeft.Y, Math.Max(3, display.Width * layout.Scale), Math.Max(2, display.Height * layout.Scale)));
        }
        context.Pop();
        var viewport = CurrentViewportCanvasRect();
        var viewportTopLeft = OverviewPoint(layout, viewport.X, viewport.Y);
        var rectangle = new Rect(viewportTopLeft.X, viewportTopLeft.Y, Math.Max(2, viewport.Width * layout.Scale), Math.Max(2, viewport.Height * layout.Scale));
        rectangle.Intersect(layout.ContentBounds);
        if (!rectangle.IsEmpty && rectangle.Width > 0 && rectangle.Height > 0)
            context.DrawRectangle(Brush(Colors.Selected.WithAlpha(30)), Pen(Colors.Selected, 1.5), rectangle);
    }

    private bool TryNavigateOverview(Point location)
    {
        if (_root is null || !TryCreateOverviewMapLayout(out var layout) || !layout.MapBounds.Contains(location)) return false;
        var x = Polyfill.Clamp(location.X, layout.ContentBounds.Left, layout.ContentBounds.Right);
        var y = Polyfill.Clamp(location.Y, layout.ContentBounds.Top, layout.ContentBounds.Bottom);
        var canvasX = layout.WorldBounds.X + (x - layout.ContentBounds.X) / layout.Scale;
        var canvasY = layout.WorldBounds.Y + (y - layout.ContentBounds.Y) / layout.Scale;
        var viewport = CurrentViewportCanvasRect();
        canvasX = Polyfill.Clamp(canvasX, layout.WorldBounds.X + viewport.Width / 2d, layout.WorldBounds.X + layout.WorldBounds.Width - viewport.Width / 2d);
        canvasY = Polyfill.Clamp(canvasY, layout.WorldBounds.Y + viewport.Height / 2d, layout.WorldBounds.Y + layout.WorldBounds.Height - viewport.Height / 2d);
        _root.SetViewport(_root.Zoom, ActualWidth / 2d - canvasX * _root.Zoom, ActualHeight / 2d - canvasY * _root.Zoom);
        return true;
    }

    private bool TryCreateOverviewMapLayout(out OverviewMapLayout layout)
    {
        layout = default;
        var client = new Size(ActualWidth, ActualHeight);
        if (_root is null || _root.Document.Nodes.Count == 0 || client.Width < 240 || client.Height < 180) return false;
        var overflowing = _root.Document.Nodes.Any(node =>
        {
            var rect = WorkflowDesignerGeometry.GetNodeScreenRect(_root, node);
            return rect.X < 0 || rect.Y < 0 || rect.X + rect.Width > client.Width || rect.Y + rect.Height > client.Height;
        });
        if (!overflowing)
        {
            _overviewAnchorViewport = null;
            return false;
        }
        var viewport = CurrentViewportCanvasRect();
        if (!_overviewAnchorViewport.HasValue || !_overviewAnchorZoom.Equals(_root.Zoom) || _overviewAnchorSize != client)
        {
            _overviewAnchorViewport = viewport;
            _overviewAnchorZoom = _root.Zoom;
            _overviewAnchorSize = client;
        }
        var anchor = _overviewAnchorViewport.Value;
        var bounds = _root.GetDisplayBounds()!.Value;
        var minX = Math.Min(anchor.X, bounds.X);
        var minY = Math.Min(anchor.Y, bounds.Y);
        var maxX = Math.Max(anchor.X + anchor.Width, bounds.X + bounds.Width);
        var maxY = Math.Max(anchor.Y + anchor.Height, bounds.Y + bounds.Height);
        var padding = Math.Max(24d, Math.Max(maxX - minX, maxY - minY) * 0.035d);
        var horizontal = padding + viewport.Width / 2d;
        var vertical = padding + viewport.Height / 2d;
        var world = new WorkflowDesignerRect(minX - horizontal, minY - vertical,
            Math.Max(1, maxX - minX + horizontal * 2), Math.Max(1, maxY - minY + vertical * 2));
        const double margin = 12;
        var mapWidth = Math.Min(220, Math.Max(170, client.Width / 4));
        var mapHeight = Math.Min(155, Math.Max(120, client.Height / 4));
        var map = new Rect(client.Width - mapWidth - margin, margin, mapWidth, mapHeight);
        var inner = new Rect(map.X + 7, map.Y + 23, map.Width - 14, map.Height - 30);
        var scale = Math.Min(inner.Width / world.Width, inner.Height / world.Height);
        var contentWidth = world.Width * scale;
        var contentHeight = world.Height * scale;
        var content = new Rect(inner.X + (inner.Width - contentWidth) / 2, inner.Y + (inner.Height - contentHeight) / 2, contentWidth, contentHeight);
        layout = new OverviewMapLayout(map, content, world, scale);
        return true;
    }

    private WorkflowDesignerRect CurrentViewportCanvasRect()
    {
        var topLeft = WorkflowDesignerGeometry.ScreenToCanvas(_root!, 0, 0);
        return new WorkflowDesignerRect(topLeft.X, topLeft.Y, ActualWidth / _root!.Zoom, ActualHeight / _root.Zoom);
    }

    private static Point OverviewPoint(OverviewMapLayout layout, double x, double y) => new(
        layout.ContentBounds.X + (x - layout.WorldBounds.X) * layout.Scale,
        layout.ContentBounds.Y + (y - layout.WorldBounds.Y) * layout.Scale);

    private readonly record struct OverviewMapLayout(Rect MapBounds, Rect ContentBounds, WorkflowDesignerRect WorldBounds, double Scale);

    // ===== 交互 =====

    /// <inheritdoc />
    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        e.Effects = ToolboxDragEffect(e);
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effects = ToolboxDragEffect(e);
        e.Handled = true;
    }

    private DragDropEffects ToolboxDragEffect(DragEventArgs e) =>
        !ReadOnly && e.Data?.GetDataPresent(typeof(WorkflowToolboxItem)) == true ? DragDropEffects.Copy : DragDropEffects.None;

    /// <inheritdoc />
    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (ReadOnly || _root is null || e.Data?.GetData(typeof(WorkflowToolboxItem)) is not WorkflowToolboxItem item) return;
        e.Handled = true;
        var client = e.GetPosition(this);
        Activate(SessionAt(client.X, client.Y));
        var session = _session!;
        Ui.Run(this, () =>
        {
            var canvas = session.ToStoredPoint(WorkflowDesignerGeometry.ScreenToCanvas(session, client.X, client.Y));
            var insertion = WorkflowDesignerInteraction.HitConnectionInsertion(session, client.X, client.Y, 14);
            if (insertion is null
                || session.AddNodeOnConnection(item.NodeType, canvas.X - 90, canvas.Y - 30, insertion.Value.Connection, insertion.Value.InputSide, insertion.Value.OutputSide) is null)
                session.AddNode(item.NodeType, canvas.X - 90, canvas.Y - 30);
        }, message => InteractionError?.Invoke(this, message));
        Focus();
    }

    /// <inheritdoc />
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_root is null) return;
        var position = e.GetPosition(this);
        _pointer = position;
        HideDiagnosticTip();
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            OnDoubleClick(position);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton == MouseButton.Left && _canvasNoticeBounds is { } canvasNotice && canvasNotice.Contains(position))
        {
            Activate(_root);
            ShowNoticePopup(_root, null, new Rect(canvasNotice.Left, canvasNotice.Bottom + 4, 0, 0));
            return;
        }
        if (e.ChangedButton == MouseButton.Left && TryNavigateOverview(position))
        {
            _mode = InteractionMode.NavigateOverview;
            CaptureMouse();
            Cursor = Cursors.Hand;
            return;
        }
        Activate(SessionAt(position.X, position.Y));
        var session = _session!;
        if (e.ChangedButton is MouseButton.Middle or MouseButton.Right)
        {
            _mode = InteractionMode.Pan;
            _panStart = position;
            _panMoved = false;
            _panButton = e.ChangedButton;
            _panOrigin = new WorkflowPoint(_root.PanX, _root.PanY);
            CaptureMouse();
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        var x = position.X;
        var y = position.Y;
        if (WorkflowDesignerGeometry.HitExpandToggle(session, x, y) is { } toggle)
        {
            Ui.Run(this, () => session.SetExpanded(toggle.Node.Id, !session.IsExpanded(toggle.Node.Id)), message => InteractionError?.Invoke(this, message));
            InvalidateVisual();
            return;
        }
        if (WorkflowDesignerGeometry.HitNoticeBadge(session, x, y) is { } noticeNode)
        {
            session.SelectNode(noticeNode.Node.Id);
            var badge = WorkflowDesignerGeometry.NoticeBadgeBounds(
                WorkflowDesignerGeometry.GetNodeScreenRect(session, noticeNode), session.Zoom, session.GetNodeNotices(noticeNode.Node.Id).Count);
            ShowNoticePopup(session, noticeNode, new Rect(badge.X, badge.Y + badge.Height + 4, 0, 0));
            return;
        }
        if (ReadOnly)
        {
            SelectReadOnly(x, y);
            return;
        }
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (WorkflowDesignerInteraction.HitWaypoint(session, x, y) is { } waypoint)
        {
            if (shift)
            {
                session.RemoveConnectionWaypoint(waypoint.Connection, waypoint.Index);
                return;
            }
            _dragConnection = waypoint.Connection;
            _dragWaypointIndex = waypoint.Index;
            _dragWaypointOrigin = waypoint.Connection.Waypoints[waypoint.Index];
            _mode = InteractionMode.MoveWaypoint;
            CaptureMouse();
            return;
        }
        if (HitConnectionLabel(x, y) is { } labelConnection)
        {
            session.SelectConnection(labelConnection);
            _dragLabelConnection = labelConnection;
            _dragLabelOrigin = labelConnection.LabelPosition;
            _mode = InteractionMode.MoveConnectionLabel;
            CaptureMouse();
            return;
        }
        var portHit = WorkflowDesignerInteraction.HitSingleOutputSideTarget(session, x, y)
            ?? HitPort(x, y, WorkflowPortDirection.Output)
            ?? HitPort(x, y, WorkflowPortDirection.Input);
        if (portHit.HasValue)
        {
            session.SelectNode(portHit.Value.Node.Node.Id);
            _connectionStart = portHit;
            _portDropSide = portHit.Value.Side;
            _mode = InteractionMode.MovePort;
            CaptureMouse();
            InvalidateVisual();
            return;
        }
        var node = WorkflowDesignerInteraction.HitNode(session, x, y);
        if (node is null)
        {
            if (TryBeginSegmentDrag(x, y)) return;
            if (WorkflowDesignerInteraction.HitConnection(session, x, y) is { } connection)
                session.SelectConnection(connection);
            else
            {
                _marqueeStart = position;
                _marqueeCurrent = position;
                _marqueeAdditive = control;
                if (!_marqueeAdditive) session.SelectNodes(Array.Empty<string>());
                _mode = InteractionMode.Marquee;
                CaptureMouse();
            }
            return;
        }
        if (control || !session.SelectedNodeIds.Contains(node.Node.Id))
            session.SelectNode(node.Node.Id, control);
        if (!session.SelectedNodeIds.Contains(node.Node.Id)) return;
        _nodeDrag = new WorkflowNodeDragOperation(session, WorkflowDesignerGeometry.ScreenToCanvas(session, x, y));
        _mode = InteractionMode.MoveNode;
        CaptureMouse();
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        _pointer = position;
        var session = _session;
        if (session is null || _root is null) return;
        var x = position.X;
        var y = position.Y;
        switch (_mode)
        {
            case InteractionMode.Pan:
                if (Math.Abs(x - _panStart.X) + Math.Abs(y - _panStart.Y) > 3)
                {
                    _panMoved = true;
                    Cursor = Cursors.SizeAll;
                }
                _root.SetViewport(_root.Zoom, _panOrigin.X + x - _panStart.X, _panOrigin.Y + y - _panStart.Y);
                break;
            case InteractionMode.NavigateOverview:
                TryNavigateOverview(position);
                break;
            case InteractionMode.MoveNode when _nodeDrag is not null:
                _nodeDrag.Update(WorkflowDesignerGeometry.ScreenToCanvas(session, x, y));
                InvalidateVisual();
                break;
            case InteractionMode.MoveWaypoint when _dragConnection is not null && _dragWaypointIndex >= 0:
                _dragConnection.Waypoints[_dragWaypointIndex] = session.ToStoredPoint(session.SnapPoint(WorkflowDesignerGeometry.ScreenToCanvas(session, x, y)));
                InvalidateVisual();
                break;
            case InteractionMode.MoveConnectionLabel when _dragLabelConnection is not null:
                _dragLabelConnection.LabelPosition = WorkflowDesignerInteraction.ProjectPathPosition(
                    WorkflowDesignerInteraction.GetConnectionPath(session, _dragLabelConnection), x, y);
                InvalidateVisual();
                break;
            case InteractionMode.MoveSegment when _segmentConnection is not null:
            {
                var current = session.SnapPoint(WorkflowDesignerGeometry.ScreenToCanvas(session, x, y));
                var delta = _segmentIsHorizontal ? new WorkflowPoint(0, current.Y - _dragStartCanvas.Y) : new WorkflowPoint(current.X - _dragStartCanvas.X, 0);
                var updated = _segmentWorkingWaypoints.ToArray();
                updated[_segmentFirstWaypointIndex] = new WorkflowPoint(updated[_segmentFirstWaypointIndex].X + delta.X, updated[_segmentFirstWaypointIndex].Y + delta.Y);
                updated[_segmentSecondWaypointIndex] = new WorkflowPoint(updated[_segmentSecondWaypointIndex].X + delta.X, updated[_segmentSecondWaypointIndex].Y + delta.Y);
                WorkflowDesignerInteraction.SetLiveWaypoints(_segmentConnection, updated);
                InvalidateVisual();
                break;
            }
            case InteractionMode.MovePort when _connectionStart.HasValue:
            {
                var rect = WorkflowDesignerGeometry.GetNodeScreenRect(session, _connectionStart.Value.Node);
                _portDropSide = WorkflowDesignerInteraction.NearestSide(rect, x, y);
                if (_connectionStart.Value.Port.Direction == WorkflowPortDirection.Output && !WorkflowDesignerInteraction.IsNearRect(rect, x, y, 42))
                {
                    _mode = InteractionMode.Connect;
                    _portDropSide = null;
                }
                Cursor = _mode == InteractionMode.MovePort ? Cursors.SizeAll : Cursors.Cross;
                InvalidateVisual();
                break;
            }
            case InteractionMode.Connect:
                InvalidateVisual();
                break;
            case InteractionMode.Marquee:
                _marqueeCurrent = position;
                InvalidateVisual();
                break;
            case InteractionMode.None:
            {
                var hover = SessionAt(x, y);
                SetHoverNode(hover, WorkflowDesignerInteraction.HitHoverNode(hover, x, y)?.Node.Id);
                UpdateDiagnosticTip(hover, position);
                UpdateHoverCursor(hover, position);
                break;
            }
        }
    }

    private void UpdateHoverCursor(WorkflowDesignerSession session, Point position)
    {
        if (ReadOnly)
        {
            Cursor = WorkflowDesignerGeometry.HitExpandToggle(session, position.X, position.Y) is not null
                || WorkflowDesignerGeometry.HitNoticeBadge(session, position.X, position.Y) is not null
                || _canvasNoticeBounds?.Contains(position) == true
                || (TryCreateOverviewMapLayout(out var map) && map.MapBounds.Contains(position))
                    ? Cursors.Hand : null;
            return;
        }
        if (WorkflowDesignerGeometry.HitExpandToggle(session, position.X, position.Y) is not null
            || WorkflowDesignerGeometry.HitNoticeBadge(session, position.X, position.Y) is not null
            || _canvasNoticeBounds?.Contains(position) == true
            || (TryCreateOverviewMapLayout(out var layout) && layout.MapBounds.Contains(position)))
            Cursor = Cursors.Hand;
        else if (WorkflowDesignerInteraction.HitWaypoint(session, position.X, position.Y) is not null)
            Cursor = Cursors.SizeAll;
        else if (WorkflowDesignerInteraction.HitPort(session, position.X, position.Y, WorkflowPortDirection.Output, null) is not null)
            Cursor = Cursors.Cross;
        else
            Cursor = null;
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHoverNode(null, null);
        HideDiagnosticTip();
    }

    private void SetHoverNode(WorkflowDesignerSession? session, string? nodeId)
    {
        if (string.Equals(_hoverNodeId, nodeId, StringComparison.Ordinal) && ReferenceEquals(_hoverSession, session)) return;
        _hoverNodeId = nodeId;
        _hoverSession = nodeId is null ? null : session;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        var session = _session;
        if (session is null) return;
        var position = e.GetPosition(this);
        if (_mode == InteractionMode.Pan && _panButton == MouseButton.Right && e.ChangedButton == MouseButton.Right && !_panMoved && !ReadOnly)
        {
            // 右键没拖动：在连线上弹出连线菜单，在节点上弹出节点菜单，空白处弹出画布菜单。
            ResetInteraction();
            ShowContextMenu(session, position);
            e.Handled = true;
            return;
        }
        Ui.Run(this, () => CommitInteraction(session, position), message => InteractionError?.Invoke(this, message));
        ResetInteraction();
    }

    private void CommitInteraction(WorkflowDesignerSession session, Point position)
    {
        switch (_mode)
        {
            case InteractionMode.MoveNode when _nodeDrag is not null:
                _nodeDrag.Commit();
                break;
            case InteractionMode.MoveWaypoint when _dragConnection is not null && _dragWaypointIndex >= 0:
            {
                var finalPoint = _dragConnection.Waypoints[_dragWaypointIndex];
                _dragConnection.Waypoints[_dragWaypointIndex] = _dragWaypointOrigin;
                session.MoveConnectionWaypoint(_dragConnection, _dragWaypointIndex, finalPoint);
                break;
            }
            case InteractionMode.MoveConnectionLabel when _dragLabelConnection is not null:
            {
                var labelPosition = _dragLabelConnection.LabelPosition;
                _dragLabelConnection.LabelPosition = _dragLabelOrigin;
                session.SetConnectionLabelPosition(_dragLabelConnection, labelPosition);
                break;
            }
            case InteractionMode.MoveSegment when _segmentConnection is not null:
            {
                var final = _segmentConnection.Waypoints.ToArray();
                WorkflowDesignerInteraction.SetLiveWaypoints(_segmentConnection, _segmentOriginalWaypoints);
                session.ReplaceConnectionWaypoints(_segmentConnection, final);
                break;
            }
            case InteractionMode.Marquee:
            {
                var marquee = new Rect(_marqueeStart, _marqueeCurrent);
                session.SelectNodes(WorkflowDesignerInteraction.GetNodeIdsInScreenRect(session,
                    new WorkflowDesignerRect(marquee.X, marquee.Y, marquee.Width, marquee.Height)), _marqueeAdditive);
                break;
            }
            case InteractionMode.MovePort when _connectionStart.HasValue && _portDropSide.HasValue:
                session.SetPortSide(_connectionStart.Value.Node.Node.Id, _connectionStart.Value.Port.Direction, _connectionStart.Value.Port.Key, _portDropSide.Value);
                break;
            case InteractionMode.Connect when _connectionStart.HasValue:
                if (HitPort(position.X, position.Y, WorkflowPortDirection.Input) is { } target)
                    session.Connect(_connectionStart.Value.Node.Node.Id, _connectionStart.Value.Port.Key, target.Node.Node.Id, target.Port.Key,
                        _connectionStart.Value.Side, target.Side);
                break;
        }
    }

    private void ResetInteraction()
    {
        _nodeDrag = null;
        _dragConnection = null;
        _dragLabelConnection = null;
        _dragWaypointIndex = -1;
        _segmentConnection = null;
        _segmentOriginalWaypoints = Array.Empty<WorkflowPoint>();
        _segmentWorkingWaypoints = Array.Empty<WorkflowPoint>();
        _segmentFirstWaypointIndex = -1;
        _segmentSecondWaypointIndex = -1;
        _connectionStart = null;
        _portDropSide = null;
        _mode = InteractionMode.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Cursor = null;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_mode is InteractionMode.None or InteractionMode.Pan or InteractionMode.NavigateOverview) return;
        // 拖动中失去捕获（切换窗口等）：撤回未提交的修改。
        CancelInteraction();
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_root is null) return;
        var position = e.GetPosition(this);
        var canvasPoint = WorkflowDesignerGeometry.ScreenToCanvas(_root, position.X, position.Y);
        var zoom = Polyfill.Clamp(_root.Zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), 0.25, 2.5);
        _root.SetViewport(zoom, position.X - canvasPoint.X * zoom, position.Y - canvasPoint.Y * zoom);
        e.Handled = true;
    }

    private void SelectReadOnly(double x, double y)
    {
        var session = _session!;
        if (WorkflowDesignerInteraction.HitNode(session, x, y) is { } node) session.SelectNode(node.Node.Id);
        else if (WorkflowDesignerInteraction.HitConnection(session, x, y) is { } connection) session.SelectConnection(connection);
        else session.SelectNodes(Array.Empty<string>());
    }

    private void OnDoubleClick(Point position)
    {
        if (_root is null || ReadOnly) return;
        Activate(SessionAt(position.X, position.Y));
        var session = _session!;
        if (WorkflowDesignerGeometry.HitExpandToggle(session, position.X, position.Y) is not null) return;
        if (WorkflowDesignerInteraction.HitNode(session, position.X, position.Y) is { } node)
        {
            session.SelectNode(node.Node.Id);
            NodeEditRequested?.Invoke(this, node.Node);
            return;
        }
        if (HitConnectionLabel(position.X, position.Y) is { } labelled)
        {
            session.SelectConnection(labelled);
            EditConnectionNote(session, labelled);
            return;
        }
        if (WorkflowDesignerInteraction.HitConnection(session, position.X, position.Y) is { } connection)
        {
            session.SelectConnection(connection);
            session.AddConnectionWaypoint(connection, session.ToStoredPoint(WorkflowDesignerGeometry.ScreenToCanvas(session, position.X, position.Y)));
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var session = _session;
        if (session is null || e.Handled) return;
        var control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && _mode != InteractionMode.None)
        {
            CancelInteraction();
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (control && key == Key.A) { session.SelectNodes(session.Document.Nodes.Select(node => node.Node.Id)); e.Handled = true; return; }
        if (control && key == Key.C) { e.Handled = session.CopySelection(); return; }
        if (ReadOnly) return;
        Ui.Run(this, () =>
        {
            if (control && key == Key.V) e.Handled = session.PasteSelection().Count > 0;
            else if (control && key == Key.Z) e.Handled = session.Undo();
            else if (control && key == Key.Y) e.Handled = session.Redo();
            else if (key == Key.Delete && session.SelectedNodeIds.Count > 0) e.Handled = session.RemoveSelectedNodes();
            else if (key == Key.Delete && session.SelectedConnection is { } connection) e.Handled = session.RemoveConnection(connection);
            else if (key is Key.Left or Key.Right or Key.Up or Key.Down && session.SelectedNodeIds.Count > 0 && Keyboard.Modifiers == ModifierKeys.None)
                e.Handled = NudgeSelection(session, key);
        }, message => InteractionError?.Invoke(this, message));
    }

    // 方向键微调选中节点（按网格步进一次，一次撤销记录）。
    private static bool NudgeSelection(WorkflowDesignerSession session, Key key)
    {
        var start = new WorkflowPoint(0, 0);
        const double step = 10;
        var drag = new WorkflowNodeDragOperation(session, start);
        drag.Update(key switch
        {
            Key.Left => new WorkflowPoint(-step, 0),
            Key.Right => new WorkflowPoint(step, 0),
            Key.Up => new WorkflowPoint(0, -step),
            _ => new WorkflowPoint(0, step)
        });
        drag.Commit();
        return true;
    }

    private bool TryBeginSegmentDrag(double x, double y)
    {
        var session = _session!;
        foreach (var connection in session.Document.Connections.Reverse())
        {
            var points = WorkflowDesignerInteraction.GetConnectionPath(session, connection);
            for (var index = 1; index < points.Count - 2; index++)
            {
                if (WorkflowDesignerInteraction.DistanceToSegment(x, y, points[index], points[index + 1]) > 7) continue;
                session.SelectConnection(connection);
                _segmentConnection = connection;
                _segmentOriginalWaypoints = connection.Waypoints.ToArray();
                _segmentWorkingWaypoints = points.Skip(1).Take(points.Count - 2)
                    .Select(point => session.ToStoredPoint(WorkflowDesignerGeometry.ScreenToCanvas(session, point.X, point.Y))).ToArray();
                _segmentFirstWaypointIndex = index - 1;
                _segmentSecondWaypointIndex = index;
                _segmentIsHorizontal = Math.Abs(points[index].Y - points[index + 1].Y) < 0.1;
                _dragStartCanvas = WorkflowDesignerGeometry.ScreenToCanvas(session, x, y);
                WorkflowDesignerInteraction.SetLiveWaypoints(connection, _segmentWorkingWaypoints);
                _mode = InteractionMode.MoveSegment;
                CaptureMouse();
                Cursor = _segmentIsHorizontal ? Cursors.SizeNS : Cursors.SizeWE;
                return true;
            }
        }
        return false;
    }

    private void CancelInteraction()
    {
        if (_dragLabelConnection is not null) _dragLabelConnection.LabelPosition = _dragLabelOrigin;
        if (_dragConnection is not null && _dragWaypointIndex >= 0 && _dragWaypointIndex < _dragConnection.Waypoints.Count)
            _dragConnection.Waypoints[_dragWaypointIndex] = _dragWaypointOrigin;
        if (_segmentConnection is not null) WorkflowDesignerInteraction.SetLiveWaypoints(_segmentConnection, _segmentOriginalWaypoints);
        _nodeDrag?.Cancel();
        _mode = InteractionMode.None;
        ResetInteraction();
    }

    private WorkflowPortHit? HitPort(double x, double y, WorkflowPortDirection direction) =>
        _session is null
            ? null
            : WorkflowDesignerInteraction.HitPort(_session, x, y, direction,
                _mode == InteractionMode.Connect && _connectionStart?.Port.Direction == WorkflowPortDirection.Output ? _connectionStart.Value.Node : null);

    private void OnSessionChanged(object? sender, WorkflowDesignerChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnSessionChanged(sender, e)));
            return;
        }
        if (e.Kind == WorkflowDesignerChangeKind.Document)
        {
            _overviewAnchorViewport = null;
            GroupDiagnostics();
        }
        if (e.Kind is WorkflowDesignerChangeKind.Document or WorkflowDesignerChangeKind.Viewport
            && _root is not null && !ReferenceEquals(_session, _root) && _mode == InteractionMode.None
            && !_root.SelfAndExpandedSessions().Any(session => ReferenceEquals(session, _session)))
            Activate(_root);
        InvalidateVisual();
    }

    // ===== 菜单、弹层、提示 =====

    private void ShowContextMenu(WorkflowDesignerSession session, Point position)
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.RelativePoint, HorizontalOffset = position.X, VerticalOffset = position.Y };
        void Do(Action action) => Ui.Run(this, action, message => InteractionError?.Invoke(this, message));
        var connection = HitConnectionLabel(position.X, position.Y) ?? WorkflowDesignerInteraction.HitConnection(session, position.X, position.Y);
        if (connection is not null)
        {
            session.SelectConnection(connection);
            menu.Items.Add(new MenuItem { Header = WorkflowDesignerInteraction.GetConnectionLabel(session, connection), IsEnabled = false });
            menu.Items.Add(Ui.MenuItem("编辑备注…", () => EditConnectionNote(session, connection), "edit"));
            if (WorkflowDesignerInteraction.CanDisableConnection(session, connection))
                menu.Items.Add(Ui.MenuItem(connection.Enabled ? "停用分支" : "启用分支", () => Do(() => session.SetConnectionEnabled(connection, !connection.Enabled))));
            if (connection.Waypoints.Count > 0)
                menu.Items.Add(Ui.MenuItem("清除拐点", () => Do(() => session.ReplaceConnectionWaypoints(connection, Array.Empty<WorkflowPoint>()))));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuItem("删除连线", () => Do(() => session.RemoveConnection(connection)), "delete"));
        }
        else if (WorkflowDesignerInteraction.HitNode(session, position.X, position.Y) is { } node)
        {
            if (!session.SelectedNodeIds.Contains(node.Node.Id)) session.SelectNode(node.Node.Id);
            menu.Items.Add(new MenuItem { Header = node.Node.Title, IsEnabled = false });
            menu.Items.Add(Ui.MenuItem("打开节点编辑", () => NodeEditRequested?.Invoke(this, node.Node), "edit"));
            if (WorkflowDesignerSession.CanExpand(node))
                menu.Items.Add(Ui.MenuItem(session.IsExpanded(node.Node.Id) ? "收起子流程" : "在画布上展开子流程",
                    () => Do(() => session.SetExpanded(node.Node.Id, !session.IsExpanded(node.Node.Id)))));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuItem("复制", () => session.CopySelection(), "copy"));
            menu.Items.Add(Ui.MenuItem("删除", () => Do(() => session.RemoveSelectedNodes()), "delete"));
        }
        else
        {
            menu.Items.Add(Ui.MenuItem("粘贴", () => Do(() => session.PasteSelection()), null));
            menu.Items.Add(Ui.MenuItem("全选", () => session.SelectNodes(session.Document.Nodes.Select(item => item.Node.Id))));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.MenuItem("撤销", () => Do(() => session.Undo()), "undo"));
            menu.Items.Add(Ui.MenuItem("重做", () => Do(() => session.Redo()), "redo"));
        }
        menu.IsOpen = true;
    }

    private void EditConnectionNote(WorkflowDesignerSession session, WorkflowConnectionModel connection)
    {
        var semantic = WorkflowPorts.GetDisplayName(connection.FromPort);
        if (WorkflowInputDialog.Ask(this, "编辑连线备注", $"固定语义：{semantic}（不可修改）。备注只用于显示，留空恢复默认。",
                connection.Note ?? string.Empty, 64, allowEmpty: true) is { } note)
            Ui.Run(this, () => session.SetConnectionNote(connection, note), message => InteractionError?.Invoke(this, message));
    }

    private void ShowNoticePopup(WorkflowDesignerSession session, WorkflowCanvasNode? node, Rect anchor)
    {
        var notices = node is null ? session.GetCanvasNotices() : session.GetNodeNotices(node.Node.Id);
        if (notices.Count == 0) return;
        if (_noticePopup is not null) _noticePopup.IsOpen = false;
        _noticePopup = WorkflowNoticePopup.Show(this, anchor, node is null ? "画布" : node.Node.Title, notices, () =>
        {
            if (node is null) session.AcknowledgeCanvasNotices();
            else session.AcknowledgeNodeNotices(node.Node.Id);
            InvalidateVisual();
        });
    }

    private void UpdateDiagnosticTip(WorkflowDesignerSession session, Point location)
    {
        IReadOnlyList<WorkflowDiagnosticItem>? items = null;
        if (_canvasDiagnosticBounds is { } chip && chip.Contains(location))
            items = _canvasDiagnostics;
        else
        {
            var path = DiagnosticPathOf(session);
            for (var i = session.Document.Nodes.Count - 1; i >= 0 && items is null; i--)
            {
                var node = session.Document.Nodes[i];
                if (!_nodeDiagnostics.TryGetValue(DiagnosticKey(path, node.Node.Id), out var list)) continue;
                var rect = WorkflowDesignerGeometry.GetNodeScreenRect(session, node);
                var badge = WorkflowDesignerGeometry.DiagnosticBadgeBounds(rect, session.Zoom);
                if (ToRect(rect).Contains(location) || ToRect(badge).Contains(location)) items = list;
            }
        }
        if (items is null) { HideDiagnosticTip(); return; }
        var text = string.Join(Environment.NewLine, items.Take(10).Select(item =>
            $"{(item.Severity == WorkflowValidationSeverity.Error ? "错误" : "警告")}：{item.Message}"
            + (string.IsNullOrWhiteSpace(item.Detail) || item.Detail == item.Message ? string.Empty
                : Environment.NewLine + "    " + item.Detail!.Replace(Environment.NewLine, Environment.NewLine + "    "))));
        if (items.Count > 10) text += Environment.NewLine + $"……共 {items.Count} 条";
        if (text == _diagnosticTipText) return;
        _diagnosticTipText = text;
        _diagnosticTip.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        _diagnosticTip.HorizontalOffset = location.X + 16;
        _diagnosticTip.VerticalOffset = location.Y + 20;
        _diagnosticTip.IsOpen = true;
    }

    private void HideDiagnosticTip()
    {
        if (_diagnosticTipText is null) return;
        _diagnosticTipText = null;
        _diagnosticTip.IsOpen = false;
    }

    // ===== 绘图工具 =====

    private FormattedText Format(string text, double size, bool bold = false, WorkflowColor? color = null) =>
#pragma warning disable CS0618 // net48 没有带 pixelsPerDip 的重载差异；这里统一用 1。
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? _boldTypeface : _typeface, Math.Max(1, size),
            color is { } value ? Brush(value) : Brushes.Black, 1.0);
#pragma warning restore CS0618

    private double MeasureWidth(string? text, double size) =>
        string.IsNullOrEmpty(text) ? 0 : Format(text!, size).WidthIncludingTrailingWhitespace;

    private void DrawTextIn(DrawingContext context, string text, Rect bounds, double size, WorkflowColor color, TextAlignment alignment, bool bold = false)
    {
        if (bounds.Width <= 1 || bounds.Height <= 1 || string.IsNullOrEmpty(text)) return;
        var formatted = Format(text, size, bold, color);
        formatted.MaxTextWidth = bounds.Width;
        formatted.MaxLineCount = 1;
        formatted.Trimming = TextTrimming.CharacterEllipsis;
        formatted.TextAlignment = alignment;
        context.DrawText(formatted, new Point(bounds.X, bounds.Y + (bounds.Height - formatted.Height) / 2));
    }

    private static Rect ToRect(WorkflowDesignerRect rect) => new(rect.X, rect.Y, Math.Max(0, rect.Width), Math.Max(0, rect.Height));

    private static Brush Brush(WorkflowColor color) => WorkflowWpfTheme.Brush(color);

    private static Pen Pen(WorkflowColor color, double thickness)
    {
        var pen = new Pen(Brush(color), thickness);
        pen.Freeze();
        return pen;
    }

    private static Pen RoundPen(WorkflowColor color, double thickness)
    {
        var pen = new Pen(Brush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Geometry Polyline(params Point[] points)
    {
        var geometry = new StreamGeometry();
        if (points.Length > 0)
            using (var figure = geometry.Open())
            {
                figure.BeginFigure(points[0], false, false);
                for (var i = 1; i < points.Length; i++) figure.LineTo(points[i], true, true);
            }
        geometry.Freeze();
        return geometry;
    }

    private enum InteractionMode
    {
        None,
        MoveNode,
        Pan,
        Connect,
        MovePort,
        MoveWaypoint,
        MoveConnectionLabel,
        MoveSegment,
        Marquee,
        NavigateOverview
    }
}
