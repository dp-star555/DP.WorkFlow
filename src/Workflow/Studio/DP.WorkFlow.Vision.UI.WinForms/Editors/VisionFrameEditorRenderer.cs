using DP.Vision;
using DP.Vision.UI;
using DP.WorkFlow.UI;
using DP.WorkFlow.UI.WinForms;

namespace DP.WorkFlow.Vision.UI.WinForms;

/// <summary>独立DP.Vision原生WinForms画布Renderer。</summary>
public sealed class VisionFrameEditorRenderer : IWorkflowWinFormsNodeEditorPageRenderer, IWorkflowWinFormsNodeEditorSidePanelRenderer
{
    /// <inheritdoc/>
    public string RendererKey => VisionFrameEditorPageProvider.RendererKey;
    /// <inheritdoc/>
    public Type ModelType => typeof(VisionFrameEditorPageModel);
    /// <inheritdoc/>
    public Control CreateControl(WorkflowNodeEditorPageDescriptor page) => page.Model is VisionFrameEditorPageModel model
        ? new VisionFrameEditorControl(model) : throw new ArgumentException("Invalid frame editor model.", nameof(page));
    /// <inheritdoc/>
    public IEnumerable<WorkflowWinFormsNodeEditorSidePanel> CreateSidePanels(WorkflowNodeEditorPageDescriptor page)
    {
        if (page.Model is VisionFrameEditorPageModel model && new VisionRoiListModel(model) is { IsAvailable: true } roi)
            yield return new WorkflowWinFormsNodeEditorSidePanel("Roi", "ROI列表", new VisionRoiListControl(roi));
        // 专用部分（测量组的测量项等）的分页由平台注册表给出。
        if (page.Model is VisionFrameEditorPageModel extended)
            foreach (var panel in VisionFrameEditorPanels.SidePanels(extended)) yield return panel;
        if (page.Model is VisionFrameEditorPageModel { IsAuthoringCanvas: false } results)
            yield return new WorkflowWinFormsNodeEditorSidePanel("ResultTable", "结果表格", new VisionResultTableControl(results));
        if (page.Model is VisionFrameEditorPageModel { IsAuthoringCanvas: false } histogram)
            yield return new WorkflowWinFormsNodeEditorSidePanel("Histogram", "直方图", new VisionHistogramControl(histogram));
    }
}

internal sealed class VisionFrameEditorControl : UserControl
{
    private static ModernUI.WinForms.ModernTheme Theme => DP.WorkFlow.UI.WinForms.WorkflowWinFormsTheme.Modern;
    private readonly VisionFrameEditorPageModel _model;
    private readonly DP.Vision.Winform.VisionCanvasControl _canvas = new() { Dock = DockStyle.Fill };
    private readonly ModernUI.WinForms.ModernToolStrip _toolbar = new() { Dock = DockStyle.Top, Theme = Theme };
    private readonly ModernUI.WinForms.ModernSelect _source = ToolSelect(130);
    private readonly ModernUI.WinForms.ModernSelect _tool = ToolSelect(140);
    private readonly ModernUI.WinForms.ModernSelect _purpose = ToolSelect(80);
    private readonly ModernUI.WinForms.ModernSelect _shape = ToolSelect(140);
    private readonly ToolStripControlHost? _shapeHost;
    private readonly ToolStripButton? _run, _previous, _next;
    private ToolStripButton? _live;
    private readonly ToolStripDropDownButton? _load;
    private readonly ToolStripMenuItem? _upstream;
    private readonly ToolStripLabel _imageName = new() { ForeColor = Theme.Text };
    private readonly ModernUI.WinForms.ModernInputNumber _radius = new() { Size = new Size(90, 30), Minimum = 1, Maximum = 500, Value = 10, Theme = Theme };
    private readonly ToolStripControlHost _toolHost, _purposeHost, _radiusHost;
    private readonly ImageList _toolIcons = new() { ImageSize = new Size(IconPixels, IconPixels), ColorDepth = ColorDepth.Depth32Bit };
    // 工具栏宿主控件及其宽度依据：宽度=最长文字+额外留白（逻辑像素），高度统一，随DPI和字体重新计算。
    private readonly List<(ToolStripControlHost Host, Func<IEnumerable<string>> Texts, int Extra)> _fitted = new();
    private const int ControlHeight = 32, IconPixels = 32;
    private readonly IReadOnlyList<VisionFrameView> _views;
    private IReadOnlyList<RoiToolChoice> _tools = Array.Empty<RoiToolChoice>();
    private bool? _toolsForMaking;
    private bool _syncing;
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 52, AutoEllipsis = true };
    private readonly VisionResultCardControl _card = new();
    // 专用部分在画布旁的内嵌面板（如模板制作区），由平台注册表给出。
    private readonly List<Control> _panes = new();

    private readonly Action<PointD>? _pick;
    private readonly Func<bool>? _picking;
    private string? _fittedFrame;
    internal VisionFrameEditorControl(VisionFrameEditorPageModel model, bool templatePane = true, Action<PointD>? pick = null, Func<bool>? picking = null)
    {
        _model = model; _pick = pick; _picking = picking;
        _views = model.Views;
        _source.Items.AddRange(_views.Cast<object>().ToArray());
        SetViewCore(model.DefaultView);

        // 统一工具栏：运行 | 加载 | 图展示 | ROI | 卡尺 | 掩膜、自适应；节点不支持的组隐藏。
        if (model.CanRun)
            _run = IconButton("运行本节点一次（用当前参数和输入图像，结果只显示在本窗口，不写入流程）", ModernUI.WinForms.ModernIconKind.Play,
                () => Command(async () => { await model.RunOnceAsync(); SetView(1); }));
        if (model.CanRun)
        {
            // 实时预览：改参数、画 ROI、拖卡尺后自动运行本节点（停顿 0.3 秒，新修改取消旧的一次）。
            var live = _live = new ToolStripButton("实时") { CheckOnClick = true, Checked = model.LivePreview, ForeColor = Theme.Text,
                ToolTipText = "实时预览：修改参数或 ROI 后自动运行本节点（不写入流程）", AutoToolTip = false, Padding = new Padding(4) };
            live.CheckedChanged += (_, _) => { if (_syncing) return; model.LivePreview = live.Checked; if (live.Checked) model.RequestLivePreview(); };
            _toolbar.Items.Add(live);
        }
        if (model.CanLoadFiles)
        {
            _load = new ToolStripDropDownButton("加载", ModernUI.WinForms.ModernIcons.CreateBitmap(ModernUI.WinForms.ModernIconKind.FolderOpen, Theme.Text, IconPixels))
            { DisplayStyle = ToolStripItemDisplayStyle.Image, ToolTipText = "加载输入图像", AutoToolTip = false, Padding = new Padding(4) };
            _upstream = new ToolStripMenuItem("上游图像", null, (_, _) => { model.UseUpstreamImage(); SetView(0); });
            _load.DropDownItems.Add(_upstream);
            _load.DropDownItems.Add(new ToolStripMenuItem("打开图像文件…", null, (_, _) =>
            {
                using var dialog = new OpenFileDialog { Title = "加载图像", Filter = "图像|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|全部文件|*.*" };
                if (dialog.ShowDialog(this) == DialogResult.OK) Command(async () => { await model.LoadImageFileAsync(dialog.FileName); SetView(0); });
            }));
            _load.DropDownItems.Add(new ToolStripMenuItem("打开文件夹…", null, (_, _) =>
            {
                using var dialog = new FolderBrowserDialog { Description = "加载文件夹中的图像（按文件名排序）" };
#if !NETFRAMEWORK
                dialog.UseDescriptionForTitle = true;
#endif
                if (dialog.ShowDialog(this) == DialogResult.OK) Command(async () => { await model.LoadFolderAsync(dialog.SelectedPath); SetView(0); });
            }));
            _toolbar.Items.Add(_load);
            _previous = IconButton("上一张", ModernUI.WinForms.ModernIconKind.ChevronLeft, () => Command(async () => { await model.StepFolderAsync(-1); SetView(0); }));
            _next = IconButton("下一张", ModernUI.WinForms.ModernIconKind.ChevronRight, () => Command(async () => { await model.StepFolderAsync(1); SetView(0); }));
            _toolbar.Items.Add(_imageName);
        }
        if (_toolbar.Items.Count > 0) _toolbar.Items.Add(new ToolStripSeparator());
        _toolbar.Items.Add(Fit(Host(_source, "图展示：输入、结果及节点的分步图像"), () => _views.Select(v => v.Text), 44));
        _toolbar.Items.Add(new ToolStripSeparator());

        // ROI：区域类型下拉框带图标；用途同时作用于选中的ROI和画笔；半径只在画笔/橡皮下出现。
        foreach (var (tool, icon) in ToolIcons)
            _toolIcons.Images.Add(tool.ToString(), ModernUI.WinForms.ModernIcons.CreateBitmap(icon, Theme.Text, IconPixels));
        _tool.ImageList = _toolIcons; _tool.ImageKeyMember = nameof(RoiToolChoice.Tool);
        _tool.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing || _tool.SelectedItem is not RoiToolChoice choice || _canvas.Editor is not { } editor) return;
            Guard(() => editor.Tool = choice.Tool); _canvas.Focus();
        };
        _toolbar.Items.Add(_toolHost = Fit(Host(_tool, "ROI：区域类型"), () => _tools.Select(t => t.Text), 66));
        _purpose.Items.AddRange(new object[] { "包含", "排除" });
        _purpose.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing || _purpose.SelectedIndex < 0 || _canvas.Editor is not { } editor) return;
            var purpose = _purpose.SelectedIndex == 1 ? ERoiPurpose.Exclude : ERoiPurpose.Include;
            Guard(() =>
            {
                editor.PaintPurpose = purpose;
                if (editor.Document.Rois.FirstOrDefault(r => r.Id == editor.SelectedId) is { } selected && !RoiEditor.IsPaintId(selected.Id))
                    editor.SetSelectedMetadata(purpose, selected.Enabled);
            });
        };
        _toolbar.Items.Add(_purposeHost = Fit(Host(_purpose, "包含/排除：作用于选中的区域；画笔写入所选用途"), () => new[] { "包含", "排除" }, 44));
        _radius.ValueChanged += (_, _) => { if (!_syncing && _canvas.Editor is { } editor) Guard(() => editor.BrushRadius = (double)_radius.Value); };
        _toolbar.Items.Add(_radiusHost = Fit(Host(_radius, "笔刷半径（像素）"), () => new[] { "500" }, 64));

        // 卡尺：卡尺测量可在线/扇环间切换并保持位置；找线、找圆、找矩形显示各自的布局。
        var layouts = model.CaliperLayouts;
        if (layouts.Count > 0)
        {
            foreach (var choice in VisionCaliperLayoutChoice.All) _toolIcons.Images.Add(choice.IconKey, CaliperIcon(choice.Layout));
            _shape.ImageList = _toolIcons; _shape.ImageKeyMember = nameof(VisionCaliperLayoutChoice.IconKey);
            _shape.Items.AddRange(layouts.Cast<object>().ToArray());
            _shape.Enabled = model.CanSwitchCaliperLayout;
            _shape.SelectedIndexChanged += (_, _) =>
            {
                if (_syncing || _shape.SelectedItem is not VisionCaliperLayoutChoice choice) return;
                if (_model.SetCaliperLayout(choice.Layout)) RefreshPreview();
                _canvas.Focus();
            };
            _toolbar.Items.Add(new ToolStripSeparator());
            _toolbar.Items.Add(_shapeHost = Fit(Host(_shape, "卡尺：布局"), () => layouts.Select(c => c.Text), 66));
        }
        _toolbar.Items.Add(new ToolStripSeparator());

        if (model.ShowsMaskToggle)
        {
            var showMask = IconButton("显示有效掩膜", model.ShowMask ? ModernUI.WinForms.ModernIconKind.Eye : ModernUI.WinForms.ModernIconKind.EyeOff, () => { });
            showMask.CheckOnClick = true; showMask.Checked = model.ShowMask;
            showMask.CheckedChanged += (_, _) =>
            {
                model.ShowMask = showMask.Checked;
                var old = showMask.Image;
                showMask.Image = ModernUI.WinForms.ModernIcons.CreateBitmap(showMask.Checked ? ModernUI.WinForms.ModernIconKind.Eye : ModernUI.WinForms.ModernIconKind.EyeOff, Theme.Text, IconPixels);
                old?.Dispose(); RefreshPreview();
            };
        }
        // 显示开关：所有节点共用，按显示角色和图上文字开关，只影响本窗口绘制。
        var display = new ToolStripDropDownButton("显示", ModernUI.WinForms.ModernIcons.CreateBitmap(ModernUI.WinForms.ModernIconKind.Eye, Theme.Text, IconPixels))
        { DisplayStyle = ToolStripItemDisplayStyle.Image, ToolTipText = "显示：按类型开关结果图形和图上文字", AutoToolTip = false, Padding = new Padding(4) };
        foreach (var toggle in model.Display.Items)
        {
            var item = new ToolStripMenuItem(toggle.Text) { CheckOnClick = true, Checked = toggle.Visible, Tag = toggle.Id };
            item.CheckedChanged += (_, _) => { model.SetDisplay((string)item.Tag!, item.Checked); RefreshPreview(); };
            display.DropDownItems.Add(item);
        }
        _toolbar.Items.Add(display);
        IconButton("自适应：适应窗口", ModernUI.WinForms.ModernIconKind.FitWindow, _canvas.FitToWindow);

        Controls.Add(_canvas); Controls.Add(_status);
        _canvas.Controls.Add(_card);
        if (templatePane)
            foreach (var pane in VisionFrameEditorPanels.Panes(model, new VisionFrameEditorPaneContext(SetView))) { _panes.Add(pane); Controls.Add(pane); }
        Controls.Add(_toolbar);
        _canvas.Editor = model.CanEdit ? model.Editor : null;
        _canvas.MouseClick += (_, e) =>
        {
            if (_model.MakesRegions(View)) { var point = _canvas.Viewport.ToImage(new PointD(e.X, e.Y)); if (_pick != null) _pick(point); else foreach (var pane in _panes.OfType<IVisionFramePickPane>()) pane.Pick(point); RefreshPreview(); return; }
            var imagePoint = _canvas.Viewport.ToImage(new PointD(e.X, e.Y));
            // 结果图像上点中实例时，左侧结果表格同步选中该行并高亮；点空白处取消选中。
            var caption = (View == 1 ? model.PickResultRow(imagePoint, 5 / _canvas.Viewport.Scale) : null) ?? model.Pick(imagePoint, 5 / _canvas.Viewport.Scale);
            if (View == 1) RefreshPreview();
            if (caption is not null) _status.Text = caption;
        };
        // 直方图页：光标所在像素的值画在直方图上。
        _canvas.MouseMove += (_, e) => model.HoverAt(_canvas.Viewport.ToImage(new PointD(e.X, e.Y)));
        _canvas.MouseLeave += (_, _) => model.HoverAt(null);
        if (model.EditsOnCanvas) AttachCaliper();
        _source.SelectedIndexChanged += (_, _) => RefreshPreview();
        // 预览按统一刷新时钟更新；窗口隐藏或最小化时时钟不会叫它。
        DP.WorkFlow.UI.WinForms.WorkflowRefreshClock.Subscribe(this, RefreshPreview);
        model.RegisterViewLifetime(Dispose);
        SyncToolbar();
        HandleCreated += (_, _) => FitToolbar();
        FontChanged += (_, _) => FitToolbar();

        // 异步命令：期间禁用运行按钮，失败写状态栏，结束后刷新画面和工具栏。
        async void Command(Func<Task> action)
        {
            if (_run is not null) _run.Enabled = false;
            try { await action(); }
            catch (Exception ex) { _status.Text = ex.Message; }
            finally { if (!IsDisposed) { RefreshPreview(); SyncToolbar(); } }
        }
        void Guard(Action action)
        {
            try { action(); _status.Text = _canvas.Editor?.ValidationError ?? _status.Text; }
            catch (Exception ex) { _status.Text = ex.Message; }
        }
        ToolStripButton IconButton(string text, ModernUI.WinForms.ModernIconKind icon, Action action)
        {
            var button = new ToolStripButton(text, ModernUI.WinForms.ModernIcons.CreateBitmap(icon, Theme.Text, IconPixels))
            { DisplayStyle = ToolStripItemDisplayStyle.Image, ToolTipText = text, AutoToolTip = false, Padding = new Padding(4) };
            button.Click += (_, _) => Guard(action);
            _toolbar.Items.Add(button);
            return button;
        }
    }

    // 区域工具与ModernUI矢量图标的对应关系，图标键为工具名。
    private static readonly (ERoiTool Tool, ModernUI.WinForms.ModernIconKind Icon)[] ToolIcons =
    {
        (ERoiTool.Select, ModernUI.WinForms.ModernIconKind.Pointer),
        (ERoiTool.Rectangle, ModernUI.WinForms.ModernIconKind.Rectangle),
        (ERoiTool.RotatedRectangle, ModernUI.WinForms.ModernIconKind.RotatedRectangle),
        (ERoiTool.Circle, ModernUI.WinForms.ModernIconKind.Ellipse),
        (ERoiTool.Ellipse, ModernUI.WinForms.ModernIconKind.Ellipse),
        (ERoiTool.Polygon, ModernUI.WinForms.ModernIconKind.Polygon),
        (ERoiTool.Brush, ModernUI.WinForms.ModernIconKind.Brush),
        (ERoiTool.Eraser, ModernUI.WinForms.ModernIconKind.Eraser),
    };

    /// <summary>当前视图编号（见<see cref="VisionFrameEditorPageModel.Views"/>）。</summary>
    private int View => _source.SelectedItem is VisionFrameView view ? view.Code : -1;

    /// <summary>按视图编号切换；页面没有该视图时保持不变。</summary>
    internal void SetView(int view) { SetViewCore(view); RefreshPreview(); }

    private void SetViewCore(int view)
    {
        int index = _views.ToList().FindIndex(v => v.Code == view);
        if (index >= 0) _source.SelectedIndex = index;
    }

    private ToolStripControlHost Fit(ToolStripControlHost host, Func<IEnumerable<string>> texts, int extra)
    {
        _fitted.Add((host, texts, extra));
        return host;
    }

    /// <summary>按当前DPI和字体重新计算工具栏尺寸，避免缩放后下拉框文字被截断、工具栏显得单薄。</summary>
    private void FitToolbar()
    {
        if (IsDisposed) return;
        int Scale(int logical) => LogicalToDeviceUnits(logical);
        _toolbar.SuspendLayout();
        try
        {
            _toolbar.Padding = new Padding(Scale(6), Scale(5), Scale(6), Scale(5));
            _toolbar.ImageScalingSize = new Size(Scale(20), Scale(20));
            foreach (var (host, texts, extra) in _fitted)
            {
                var control = host.Control;
                int text = texts().DefaultIfEmpty("").Max(t => TextRenderer.MeasureText(t, control.Font).Width);
                var size = new Size(Math.Min(text + Scale(extra), Scale(360)), Scale(ControlHeight)); // 文字可能很长，限制最大宽度。
                control.Size = size; host.Size = size;
                host.Margin = new Padding(Scale(2), 0, Scale(2), 0);
            }
        }
        finally { _toolbar.ResumeLayout(true); }
    }

    /// <inheritdoc/>
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitToolbar();
    }

    private static ToolStripControlHost Host(Control control, string tip) => new(control)
    {
        AutoSize = false, Size = control.Size, Margin = new Padding(2, 1, 2, 1), ToolTipText = tip
    };

    private static ModernUI.WinForms.ModernSelect ToolSelect(int width) => new()
    {
        Size = new Size(width, 30),
        Theme = Theme,
        DropDownAnimationDuration = 0
    };

    // 卡尺布局图标：直线带箭头 / 圆弧带箭头 / 矩形四边各带短卡尺。
    private static Bitmap CaliperIcon(EVisionCaliperLayout layout)
    {
        var bitmap = new Bitmap(IconPixels, IconPixels);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Text, IconPixels / 12f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
        using var thin = new Pen(Color.FromArgb(150, Theme.Text), IconPixels / 20f);
        float u = IconPixels / 32f;
        switch (layout)
        {
            case EVisionCaliperLayout.Annulus:
                graphics.DrawArc(pen, 5 * u, 7 * u, 22 * u, 22 * u, 200, 140);
                graphics.DrawLines(pen, new[] { new PointF(20 * u, 6 * u), new PointF(26 * u, 10.5f * u), new PointF(20 * u, 13 * u) });
                for (var k = 0; k < 3; k++)
                {
                    var angle = (215 + k * 40) * Math.PI / 180;
                    float cx = 16 * u, cy = 18 * u;
                    graphics.DrawLine(thin, cx + (float)Math.Cos(angle) * 7 * u, cy + (float)Math.Sin(angle) * 7 * u,
                        cx + (float)Math.Cos(angle) * 15 * u, cy + (float)Math.Sin(angle) * 15 * u);
                }
                break;
            case EVisionCaliperLayout.Rectangle:
                graphics.DrawRectangle(pen, 8 * u, 9 * u, 16 * u, 14 * u);
                foreach (var (x1, y1, x2, y2) in new[] { (16f, 5f, 16f, 13f), (16f, 19f, 16f, 27f), (4f, 16f, 12f, 16f), (20f, 16f, 28f, 16f) })
                    graphics.DrawLine(thin, x1 * u, y1 * u, x2 * u, y2 * u);
                break;
            default:
                graphics.DrawLine(pen, 5 * u, 16 * u, 27 * u, 16 * u);
                graphics.DrawLines(pen, new[] { new PointF(21 * u, 10 * u), new PointF(27 * u, 16 * u), new PointF(21 * u, 22 * u) });
                for (var k = 0; k < 3; k++) graphics.DrawLine(thin, (9 + k * 5) * u, 11 * u, (9 + k * 5) * u, 21 * u);
                break;
        }
        return bitmap;
    }

    /// <summary>卡尺图上编辑：拖动起点/终点/带宽方块/采样带内部（圆弧另有圆心与半径），松开后通知参数页刷新。</summary>
    // 图上编辑器随测量组的选中项变化，事件里总是取当前的编辑器。
    private void AttachCaliper()
    {
        double Unit() => 1 / Math.Max(1e-9, _canvas.Viewport.Scale);
        PointD ToImage(MouseEventArgs e) => _canvas.Viewport.ToImage(new PointD(e.X, e.Y));
        _canvas.MouseDown += (_, e) =>
        {
            if (_model.Caliper is not { } caliper) return;
            if (e.Button != MouseButtons.Left || !VisionFrameEditorPageModel.ShowsEditableOverlays(View)) return;
            var point = ToImage(e);
            if (caliper.Hit(point, Unit()) is { } handle) { caliper.BeginDrag(handle, point, Unit()); _canvas.Capture = true; }
        };
        _canvas.MouseMove += (_, e) =>
        {
            if (_model.Caliper is not { } caliper) return;
            var point = ToImage(e);
            if (caliper.IsDragging)
            {
                if (caliper.Drag(point)) { _model.InvalidatePreview(); RefreshPreview(); }
                return;
            }
            _canvas.Cursor = !VisionFrameEditorPageModel.ShowsEditableOverlays(View) ? Cursors.Default : caliper.Hit(point, Unit()) switch
            {
                EVisionCaliperHandle.Body or EVisionCaliperHandle.Center => Cursors.SizeAll,
                EVisionCaliperHandle.Radius or EVisionCaliperHandle.Step => Cursors.Hand,
                EVisionCaliperHandle.Width or EVisionCaliperHandle.Length => Cursors.SizeNS,
                EVisionCaliperHandle.Start or EVisionCaliperHandle.End => Cursors.Cross,
                _ => Cursors.Default
            };
        };
        _canvas.MouseUp += (_, _) =>
        {
            if (_model.Caliper is not { } caliper) return;
            if (caliper.EndDrag()) { _model.NotifyConfigurationChanged(); _model.InvalidatePreview(); RefreshPreview(); }
        };
    }

    internal void RefreshPreview()
    {
        if (IsDisposed) return;
        try
        {
            int view = View;
            _model.ImagePixelsPerScreenPixel = 1 / Math.Max(1e-9, _canvas.Viewport.Scale);
            using var frame = _model.Capture(view);
            _canvas.Editor = _model.MakesRegions(view) ? (_picking?.Invoke() == true || _panes.OfType<IVisionFramePickPane>().Any(p => p.IsPicking)) ? null : _model.ExtensionEditor(view)
                : VisionFrameEditorPageModel.ShowsEditableOverlays(view) && !_model.IsAuthoringCanvas && _model.CanEdit && _model.CoordinateEditingReady ? _model.Editor : null;
            SyncToolbar();
            _card.Show(_model.ResultCardFor(view));
            _model.UpdateHistogram(_canvas.ClientSize.Width > 0 && _canvas.ClientSize.Height > 0
                ? _canvas.Viewport.Visible(_canvas.ClientSize.Width, _canvas.ClientSize.Height) : null);
            if (frame is not null) { _canvas.Present(frame); if (_model.IsAuthoringCanvas && _fittedFrame != frame.FrameId) { _fittedFrame = frame.FrameId; _canvas.FitToWindow(); } _status.Text = _model.ExtensionStatus(view) ?? _model.Status; }
            else
            {
                if (_model.ExtensionStatus(view) is not null && _canvas.DisplayedFrameId != null) _canvas.ClearImage();
                if (_status.Text.Length == 0) _status.Text = _model.ExtensionStatus(view) ?? _model.Status;
            }
        }
        catch (Exception ex) { _canvas.Editor = null; _status.Text = ex.Message; }
    }

    // 工具栏跟随当前视图和编辑器：编辑模板制作区域时才有画笔/橡皮；画完形状后编辑器自动回到“选择”，下拉框随之同步。
    private void SyncToolbar()
    {
        bool templateMaking = _model.MakesRegions(View);
        var editor = _canvas.Editor;
        _syncing = true;
        try
        {
            if (_toolsForMaking != templateMaking)
            {
                _toolsForMaking = templateMaking;
                _tools = _model.RegionTools(templateMaking);
                _tool.Items.Clear(); _tool.Items.AddRange(_tools.Cast<object>().ToArray());
                if (IsHandleCreated) FitToolbar();
            }
            bool regions = templateMaking || _model.SupportsRegions;
            // 不支持ROI的节点隐藏ROI组；卡尺不是面积ROI，扫描线与采样带直接在图上拖动。
            _toolHost.Visible = _model.ShowsRegionTools(templateMaking); _toolHost.Enabled = editor != null;
            _purposeHost.Visible = regions; _purposeHost.Enabled = editor != null;
            if (_shapeHost is not null && _model.CaliperLayout is { } layout && !Equals(_shape.SelectedItem, layout)) _shape.SelectedItem = layout;
            if (_run is not null) _run.Enabled = !_model.IsRunning;
            if (_live is not null && _live.Checked != _model.LivePreview) _live.Checked = _model.LivePreview; // 耗时过长时模型会自动关闭
            if (_upstream is not null) _upstream.Checked = _model.ImageSource == EVisionEditorImageSource.Upstream;
            if (_previous is not null && _next is not null) _previous.Visible = _next.Visible = _model.CanStepFolder;
            _imageName.Text = _model.ImageSource == EVisionEditorImageSource.File ? _model.ImageSourceText : "";
            _radiusHost.Visible = editor?.Tool is ERoiTool.Brush or ERoiTool.Eraser;
            if (editor == null) return;
            if (RoiToolChoice.Find(_tools, editor.Tool) is { } choice && !ReferenceEquals(_tool.SelectedItem, choice)) _tool.SelectedItem = choice;
            var purpose = editor.Document.Rois.FirstOrDefault(r => r.Id == editor.SelectedId)?.Purpose ?? editor.PaintPurpose;
            int purposeIndex = purpose == ERoiPurpose.Exclude ? 1 : 0;
            if (_purpose.SelectedIndex != purposeIndex) _purpose.SelectedIndex = purposeIndex;
            var radius = Math.Min(_radius.Maximum, Math.Max(_radius.Minimum, (decimal)editor.BrushRadius));
            if (_radius.Value != radius) _radius.Value = radius;
        }
        finally { _syncing = false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _toolIcons.Dispose();
        base.Dispose(disposing);
    }
}
