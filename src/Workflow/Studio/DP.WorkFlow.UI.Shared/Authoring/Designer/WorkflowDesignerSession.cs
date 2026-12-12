using DP.WorkFlow.Persistence.Json;

namespace DP.WorkFlow.UI;

/// <summary>节点对齐方式。</summary>
public enum WorkflowNodeAlignment
{
    /// <summary>按节点左边缘对齐。</summary>
    Left,
    /// <summary>按节点右边缘对齐。</summary>
    Right,
    /// <summary>按节点上边缘对齐。</summary>
    Top,
    /// <summary>按节点下边缘对齐。</summary>
    Bottom,
    /// <summary>使节点的水平中心坐标一致。</summary>
    HorizontalCenter,
    /// <summary>使节点的垂直中心坐标一致。</summary>
    VerticalCenter
}

/// <summary>节点等距分布方向。</summary>
public enum WorkflowNodeDistribution
{
    /// <summary>沿水平方向等距分布。</summary>
    Horizontal,
    /// <summary>沿垂直方向等距分布。</summary>
    Vertical
}

/// <summary>说明设计会话发生的变化类型。</summary>
public enum WorkflowDesignerChangeKind
{
    /// <summary>画布节点、连接或配置发生变化。</summary>
    Document,
    /// <summary>节点或连接选择发生变化。</summary>
    Selection,
    /// <summary>缩放或平移视口发生变化。</summary>
    Viewport,
    /// <summary>运行时快照及节点状态发生变化。</summary>
    Runtime
}

/// <summary>设计会话变化事件。</summary>
/// <param name="Kind">类型枚举值。</param>
public sealed record WorkflowDesignerChangedEventArgs(WorkflowDesignerChangeKind Kind);

/// <summary>表示工具箱中的节点类型。</summary>
/// <param name="NodeType">节点类型键。</param>
/// <param name="DisplayName">界面显示名称。</param>
/// <param name="Category">界面分类。</param>
/// <param name="Description">用途说明。</param>
/// <param name="Icon">节点定义声明的图标（图标键或 SVG 路径数据）；为空时按类型和分类选择。</param>
public sealed record WorkflowToolboxItem(
    string NodeType,
    string DisplayName,
    string Category,
    string? Description,
    string? Icon = null)
{
    /// <summary>工具箱显示的图标，与画布节点的图标一致。</summary>
    public WorkflowNodeIcon ResolveIcon() => WorkflowNodeIcons.Resolve(NodeType, Category, Icon);
}

/// <summary>
/// 画布编辑状态、节点操作和 Undo/Redo 行为。
/// </summary>
public sealed partial class WorkflowDesignerSession
{
    private static readonly object ClipboardSync = new();
    private static string? s_clipboardJson;
    private static int s_clipboardPasteCount;
    private readonly Stack<DesignerOperation> _undo = new();
    private readonly Stack<DesignerOperation> _redo = new();
    private string? _selectedNodeId;
    private readonly HashSet<string> _selectedNodeIds = new(StringComparer.Ordinal);
    private WorkflowConnectionModel? _selectedConnection;
    private WorkflowRuntimeSnapshot? _runtimeSnapshot;

    /// <summary>初始化正式工作流文档的设计会话；构造过程只读取文档，不执行布局修复。</summary>
    /// <param name="document">目标工作流文档。</param>
    /// <param name="catalog">用于创建和查询节点的节点目录。</param>
    /// <param name="publicData">根流程的公共数据清单；编辑子画布时传入根文档的清单，为空时使用本文档的清单。</param>
    public WorkflowDesignerSession(
        WorkflowDocument document,
        WorkflowNodeCatalog catalog,
        List<WorkflowPublicDataDeclaration>? publicData = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        PublicData = publicData ?? document.PublicData;
        FitNodeSizesToContent();
    }

    /// <summary>
    /// 打开文档时按当前节点外观重算节点尺寸：旧版本保存的尺寸与现在的标题行、正文行不一致时，标题会被截断或下方留白。
    /// 尺寸由内容决定，不入撤销栈、不触发修改事件；位置保持中心横坐标和上边，不做吸附（布局规范化仍由显式命令完成）。
    /// 目录中没有的节点类型（插件未加载）保持原尺寸。
    /// </summary>
    private void FitNodeSizesToContent()
    {
        foreach (var node in Document.Nodes)
        {
            if (!Catalog.TryGet(node.Node.NodeType, out _))
            {
                // 插件未加载：保持原尺寸；文档没写尺寸时给一个能看见、能选中的默认大小。
                if (node.Width <= 0) node.Width = WorkflowDesignerGeometry.DefaultNodeWidth;
                if (node.Height <= 0) node.Height = WorkflowDesignerGeometry.DefaultNodeHeight;
                continue;
            }
            if (node.Width <= 0 || node.Height <= 0)
            {
                // 未设定尺寸的节点（代码生成、旧数据）按左上角定位，不按中心。
                EnsureNodeDisplaySize(node);
                continue;
            }
            var (centerX, top) = (node.X + node.Width / 2, node.Y);
            EnsureNodeDisplaySize(node);
            node.X = centerX - node.Width / 2;
            node.Y = top;
        }
    }

    /// <summary>获取当前正式工作流文档。</summary>
    public WorkflowDocument Document { get; }

    /// <summary>获取节点目录。</summary>
    public WorkflowNodeCatalog Catalog { get; }

    /// <summary>获取根流程的公共数据清单（R2-d）；子画布会话与根会话共用同一个清单。</summary>
    public List<WorkflowPublicDataDeclaration> PublicData { get; }

    /// <summary>登记或替换一项公共数据（按键），可撤销。</summary>
    /// <param name="declaration">登记项。</param>
    public void DeclarePublicData(WorkflowPublicDataDeclaration declaration)
    {
        Guard.NotNull(declaration);
        if (string.IsNullOrWhiteSpace(declaration.Key))
            throw new ArgumentException("公共数据键不能为空。", nameof(declaration));
        var item = declaration with { Key = declaration.Key.Trim() };
        var before = PublicData.ToArray();
        var after = before.ToList();
        var index = after.FindIndex(existing => string.Equals(existing.Key, item.Key, StringComparison.Ordinal));
        if (index >= 0) after[index] = item; else after.Add(item);
        ReplacePublicData(before, after.ToArray());
    }

    /// <summary>移除一项公共数据登记，可撤销；不存在时返回 <see langword="false"/>。</summary>
    /// <param name="key">键。</param>
    public bool RemovePublicData(string key)
    {
        var before = PublicData.ToArray();
        var after = before.Where(item => !string.Equals(item.Key, key, StringComparison.Ordinal)).ToArray();
        if (after.Length == before.Length) return false;
        ReplacePublicData(before, after);
        return true;
    }

    /// <summary>按节点的使用把尚未登记的公共数据补进清单，可撤销；返回补进的项。</summary>
    /// <param name="rootDocument">根文档；清单覆盖根画布和全部子画布。为空时使用本会话的文档。</param>
    public IReadOnlyList<WorkflowPublicDataDeclaration> DeclareMissingPublicData(WorkflowDocument? rootDocument = null)
    {
        var known = new HashSet<string>(PublicData.Select(item => item.Key), StringComparer.Ordinal);
        var added = WorkflowPublicDataManifest.Infer(rootDocument ?? Document).Where(item => known.Add(item.Key)).ToArray();
        if (added.Length > 0)
            ReplacePublicData(PublicData.ToArray(), PublicData.Concat(added).ToArray());
        return added;
    }

    private void ReplacePublicData(WorkflowPublicDataDeclaration[] before, WorkflowPublicDataDeclaration[] after)
    {
        void Apply(WorkflowPublicDataDeclaration[] items)
        {
            PublicData.Clear();
            PublicData.AddRange(items);
        }
        Execute(new DesignerOperation(() => Apply(after), () => Apply(before)));
    }

    /// <summary>获取或设置节点与手工路径点是否吸附到设计栅格（<see cref="WorkflowDesignerGeometry.GridSize"/>）。</summary>
    public bool SnapToGrid { get; set; } = true;

    /// <summary>将画布坐标吸附到当前设计栅格。</summary>
    /// <param name="point">目标坐标。</param>
    public WorkflowPoint SnapPoint(WorkflowPoint point) => SnapToGrid
        ? new WorkflowPoint(WorkflowDesignerGeometry.SnapToGrid(point.X), WorkflowDesignerGeometry.SnapToGrid(point.Y))
        : point;

    /// <summary>
    /// 吸附节点位置：横向按中心对齐（宽度为 2 格整数倍，中心与左右边同时落在栅格线上，不同宽度的节点上下仍居中对齐），
    /// 纵向按上边对齐（高度为整格，上下边都落在栅格线上）。
    /// </summary>
    /// <param name="node">目标画布节点或节点模型。</param>
    /// <param name="position">目标坐标或相对位置。</param>
    public WorkflowPoint SnapNodePosition(WorkflowCanvasNode node, WorkflowPoint position)
    {
        Guard.NotNull(node);
        if (!SnapToGrid) return position;
        return new WorkflowPoint(
            WorkflowDesignerGeometry.SnapToGrid(position.X + node.Width / 2) - node.Width / 2,
            WorkflowDesignerGeometry.SnapToGrid(position.Y));
    }

    /// <summary>获取或设置当前选中节点。</summary>
    public string? SelectedNodeId
    {
        get => _selectedNodeId;
        set
        {
            var normalized = value is not null && Document.Nodes.Any(item => item.Node.Id == value) ? value : null;
            if (_selectedNodeId == normalized
                && ((normalized is null && _selectedNodeIds.Count == 0)
                    || (normalized is not null && _selectedNodeIds.Count == 1 && _selectedNodeIds.Contains(normalized))))
            {
                return;
            }
            _selectedNodeId = normalized;
            _selectedNodeIds.Clear();
            if (normalized is not null)
            {
                _selectedNodeIds.Add(normalized);
                _selectedConnection = null;
            }
            RaiseChanged(WorkflowDesignerChangeKind.Selection);
        }
    }

    /// <summary>获取当前选中的全部节点 ID。</summary>
    public IReadOnlyCollection<string> SelectedNodeIds => _selectedNodeIds.ToArray();

    /// <summary>选择或切换一个节点。</summary>
    /// <param name="nodeId">节点标识。</param>
    /// <param name="additive">是否保留现有选择并增选。</param>
    public bool SelectNode(string nodeId, bool additive = false)
    {
        if (!Document.Nodes.Any(item => item.Node.Id == nodeId))
            return false;
        if (!additive)
            _selectedNodeIds.Clear();
        if (additive && !_selectedNodeIds.Add(nodeId))
            _selectedNodeIds.Remove(nodeId);
        else
            _selectedNodeIds.Add(nodeId);
        _selectedNodeId = _selectedNodeIds.Contains(nodeId)
            ? nodeId
            : _selectedNodeIds.LastOrDefault();
        _selectedConnection = null;
        RaiseChanged(WorkflowDesignerChangeKind.Selection);
        return true;
    }

    /// <summary>使用给定集合替换节点选择。</summary>
    /// <param name="nodeIds">要选择或处理的节点标识集合。</param>
    /// <param name="additive">是否保留现有选择并增选。</param>
    public void SelectNodes(IEnumerable<string> nodeIds, bool additive = false)
    {
        Guard.NotNull(nodeIds);
        if (!additive)
            _selectedNodeIds.Clear();
        var validIds = Document.Nodes.Select(item => item.Node.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var nodeId in nodeIds.Where(validIds.Contains))
            _selectedNodeIds.Add(nodeId);
        _selectedNodeId = _selectedNodeIds.LastOrDefault();
        _selectedConnection = null;
        RaiseChanged(WorkflowDesignerChangeKind.Selection);
    }

    /// <summary>获取当前选中连接。</summary>
    public WorkflowConnectionModel? SelectedConnection => _selectedConnection;

    /// <summary>选择连接并清除节点选择。</summary>
    /// <param name="connection">目标连接。</param>
    public bool SelectConnection(WorkflowConnectionModel? connection)
    {
        if (connection is not null && !Document.Connections.Contains(connection))
            return false;
        if (ReferenceEquals(_selectedConnection, connection) && _selectedNodeId is null)
            return true;
        _selectedConnection = connection;
        _selectedNodeId = null;
        _selectedNodeIds.Clear();
        RaiseChanged(WorkflowDesignerChangeKind.Selection);
        return true;
    }

    /// <summary>获取当前缩放比例。</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>获取水平平移量（屏幕像素）。</summary>
    public double PanX { get; private set; } = 24;

    /// <summary>获取垂直平移量（屏幕像素）。</summary>
    public double PanY { get; private set; } = 24;

    /// <summary>获取最近一次运行快照。</summary>
    public WorkflowRuntimeSnapshot? RuntimeSnapshot => _runtimeSnapshot;

    /// <summary>获取是否可以撤销。</summary>
    public bool CanUndo => UndoOwner._undo.Count > 0;

    /// <summary>获取是否可以重做。</summary>
    public bool CanRedo => UndoOwner._redo.Count > 0;

    /// <summary>设计状态变化时发生。</summary>
    public event EventHandler<WorkflowDesignerChangedEventArgs>? Changed;

    /// <summary>返回按分类和显示名称排序的工具箱项目。</summary>
    public IReadOnlyList<WorkflowToolboxItem> GetToolboxItems() => Catalog.Snapshot().Values
        .Where(descriptor => descriptor.ModelType.GetCustomAttributes(typeof(System.ComponentModel.BrowsableAttribute), true)
            .OfType<System.ComponentModel.BrowsableAttribute>().All(attribute => attribute.Browsable))
        .Select(descriptor => new WorkflowToolboxItem(
            descriptor.NodeType,
            descriptor.DisplayName ?? descriptor.NodeType,
            descriptor.Category ?? "Other",
            descriptor.Description,
            descriptor.Icon))
        .OrderBy(item => item.Category, StringComparer.Ordinal)
        .ThenBy(item => item.DisplayName, StringComparer.Ordinal)
        .ToArray();

    /// <summary>创建节点并加入画布。</summary>
    /// <param name="nodeType">节点类型键。</param>
    /// <param name="x">横坐标。</param>
    /// <param name="y">纵坐标。</param>
    public WorkflowCanvasNode AddNode(string nodeType, double x, double y)
    {
        var descriptor = Catalog.GetOrThrow(nodeType);
        var node = descriptor.Factory();
        node.Id = CreateUniqueNodeId(nodeType);
        node.Title = descriptor.DisplayName ?? nodeType;
        var maximumPortsOnSide = descriptor.GetPorts(node)
            .Where(port => port.Side is WorkflowPortSide.Left or WorkflowPortSide.Right)
            .GroupBy(port => port.Side)
            .Select(group => group.Count())
            .DefaultIfEmpty(0)
            .Max();
        var canvasNode = new WorkflowCanvasNode
        {
            Node = node,
            X = x,
            Y = y,
            Height = WorkflowDesignerGeometry.HeaderHeight + maximumPortsOnSide * WorkflowDesignerGeometry.RowHeight
        };
        EnsureNodeDisplaySize(canvasNode);
        var position = SnapNodePosition(canvasNode, new WorkflowPoint(canvasNode.X, canvasNode.Y));
        canvasNode.X = position.X;
        canvasNode.Y = position.Y;
        var previousEntryNodeId = Document.EntryNodeId;
        var assignAsEntry = string.IsNullOrWhiteSpace(previousEntryNodeId)
            && string.Equals(node.NodeType, "Start", StringComparison.Ordinal);
        Execute(new DesignerOperation(
            () =>
            {
                Document.Nodes.Add(canvasNode);
                if (assignAsEntry)
                    Document.EntryNodeId = node.Id;
            },
            () =>
            {
                Document.Nodes.Remove(canvasNode);
                if (assignAsEntry)
                    Document.EntryNodeId = previousEntryNodeId;
            }));
        SelectedNodeId = node.Id;
        return canvasNode;
    }

    /// <summary>
    /// 创建节点并插入现有连接；新节点必须同时具有输入和输出端口。
    /// 原连接会被替换为“原起点 → 新节点 → 原终点”，并作为一次 Undo 操作提交。
    /// </summary>
    /// <param name="nodeType">节点类型键。</param>
    /// <param name="x">横坐标。</param>
    /// <param name="y">纵坐标。</param>
    /// <param name="connection">目标连接。</param>
    /// <param name="inputSide">插入节点输入端口应使用的边。</param>
    /// <param name="outputSide">插入节点输出端口应使用的边。</param>
    public WorkflowCanvasNode? AddNodeOnConnection(
        string nodeType,
        double x,
        double y,
        WorkflowConnectionModel connection,
        WorkflowPortSide? inputSide = null,
        WorkflowPortSide? outputSide = null)
    {
        Guard.NotNull(connection);
        if (!Document.Connections.Contains(connection))
            return null;
        var descriptor = Catalog.GetOrThrow(nodeType);
        var node = descriptor.Factory();
        node.Id = CreateUniqueNodeId(nodeType);
        node.Title = descriptor.DisplayName ?? nodeType;
        var ports = descriptor.GetPorts(node);
        var input = ports.FirstOrDefault(port => port.Direction == WorkflowPortDirection.Input);
        var output = ports.FirstOrDefault(port => port.Direction == WorkflowPortDirection.Output);
        if (input is null || output is null)
            return null;
        var maximumPortsOnSide = ports
            .Where(port => port.Side is WorkflowPortSide.Left or WorkflowPortSide.Right)
            .GroupBy(port => port.Side)
            .Select(group => group.Count())
            .DefaultIfEmpty(0)
            .Max();
        var canvasNode = new WorkflowCanvasNode
        {
            Node = node,
            X = x,
            Y = y,
            Height = WorkflowDesignerGeometry.HeaderHeight + maximumPortsOnSide * WorkflowDesignerGeometry.RowHeight
        };
        EnsureNodeDisplaySize(canvasNode);
        var position = SnapNodePosition(canvasNode, new WorkflowPoint(canvasNode.X, canvasNode.Y));
        canvasNode.X = position.X;
        canvasNode.Y = position.Y;
        if (inputSide.HasValue)
            canvasNode.SetPortSide(WorkflowPortDirection.Input, input.Key, inputSide.Value);
        if (outputSide.HasValue)
            canvasNode.SetPortSide(WorkflowPortDirection.Output, output.Key, outputSide.Value);
        var connectionIndex = Document.Connections.IndexOf(connection);
        var incoming = new WorkflowConnectionModel
        {
            FromNodeId = connection.FromNodeId,
            FromPort = connection.FromPort,
            ToNodeId = node.Id,
            ToPort = input.Key,
            FromSide = connection.FromSide,
            ToSide = inputSide
        };
        var outgoing = new WorkflowConnectionModel
        {
            FromNodeId = node.Id,
            FromPort = output.Key,
            ToNodeId = connection.ToNodeId,
            ToPort = connection.ToPort,
            FromSide = outputSide,
            ToSide = connection.ToSide
        };
        Execute(new DesignerOperation(
            () =>
            {
                Document.Connections.Remove(connection);
                Document.Nodes.Add(canvasNode);
                Document.Connections.Insert(Math.Min(connectionIndex, Document.Connections.Count), incoming);
                Document.Connections.Insert(Math.Min(connectionIndex + 1, Document.Connections.Count), outgoing);
            },
            () =>
            {
                Document.Connections.Remove(incoming);
                Document.Connections.Remove(outgoing);
                Document.Nodes.Remove(canvasNode);
                Document.Connections.Insert(Math.Min(connectionIndex, Document.Connections.Count), connection);
            }));
        SelectedNodeId = node.Id;
        return canvasNode;
    }

    /// <summary>删除节点及其全部连接。</summary>
    /// <param name="nodeId">节点标识。</param>
    public bool RemoveNode(string nodeId)
    {
        var canvasNode = Document.Nodes.FirstOrDefault(item => item.Node.Id == nodeId);
        if (canvasNode is null)
            return false;
        var nodeIndex = Document.Nodes.IndexOf(canvasNode);
        var connections = Document.Connections
            .Select((connection, index) => (Connection: connection, Index: index))
            .Where(item => item.Connection.FromNodeId == nodeId || item.Connection.ToNodeId == nodeId)
            .ToArray();
        var previousEntryNodeId = Document.EntryNodeId;
        var removesEntry = string.Equals(previousEntryNodeId, nodeId, StringComparison.Ordinal);
        Execute(new DesignerOperation(
            () =>
            {
                foreach (var item in connections.OrderByDescending(item => item.Index))
                    Document.Connections.Remove(item.Connection);
                Document.Nodes.Remove(canvasNode);
                if (removesEntry)
                    Document.EntryNodeId = string.Empty;
            },
            () =>
            {
                Document.Nodes.Insert(Math.Min(nodeIndex, Document.Nodes.Count), canvasNode);
                foreach (var item in connections.OrderBy(item => item.Index))
                    Document.Connections.Insert(Math.Min(item.Index, Document.Connections.Count), item.Connection);
                if (removesEntry)
                    Document.EntryNodeId = previousEntryNodeId;
            }));
        if (_selectedNodeIds.Remove(nodeId))
        {
            _selectedNodeId = _selectedNodeIds.LastOrDefault();
            RaiseChanged(WorkflowDesignerChangeKind.Selection);
        }
        if (_selectedConnection is not null
            && connections.Any(item => ReferenceEquals(item.Connection, _selectedConnection)))
        {
            SelectConnection(null);
        }
        return true;
    }

    /// <summary>将现有节点设置为文档入口，并记录 Undo/Redo。</summary>
    /// <param name="nodeId">必须存在于当前文档语义图中的节点 ID。</param>
    /// <returns>入口发生变化时返回 true。</returns>
    public bool SetEntryNode(string nodeId)
    {
        _ = GetCanvasNodeOrThrow(nodeId);
        if (string.Equals(Document.EntryNodeId, nodeId, StringComparison.Ordinal))
            return false;
        var previous = Document.EntryNodeId;
        Execute(new DesignerOperation(
            () => Document.EntryNodeId = nodeId,
            () => Document.EntryNodeId = previous));
        return true;
    }

    /// <summary>移动节点并记录一次可撤销操作。</summary>
    /// <param name="nodeId">节点标识。</param>
    /// <param name="x">横坐标。</param>
    /// <param name="y">纵坐标。</param>
    public bool MoveNode(string nodeId, double x, double y)
    {
        var item = Document.Nodes.FirstOrDefault(node => node.Node.Id == nodeId);
        if (item is null)
            return false;
        var snapped = SnapNodePosition(item, new WorkflowPoint(x, y));
        x = snapped.X;
        y = snapped.Y;
        if (item.X.Equals(x) && item.Y.Equals(y))
            return false;
        var oldX = item.X;
        var oldY = item.Y;
        Execute(new DesignerOperation(
            () => { item.X = x; item.Y = y; },
            () => { item.X = oldX; item.Y = oldY; }));
        return true;
    }

    /// <summary>以单个 Undo 操作移动多个节点。</summary>
    /// <param name="positions">节点标识到目标位置的映射。</param>
    public bool MoveNodes(IReadOnlyDictionary<string, WorkflowPoint> positions)
    {
        Guard.NotNull(positions);
        var changes = Document.Nodes
            .Where(item => positions.ContainsKey(item.Node.Id))
            .Select(item => (Node: item, Old: new WorkflowPoint(item.X, item.Y), New: positions[item.Node.Id]))
            .Where(item => item.Old != item.New)
            .ToArray();
        if (changes.Length == 0)
            return false;
        var deltas = changes.ToDictionary(
            item => item.Node.Node.Id,
            item => new WorkflowPoint(item.New.X - item.Old.X, item.New.Y - item.Old.Y),
            StringComparer.Ordinal);
        var waypointChanges = Document.Connections
            .Where(connection => connection.Waypoints.Count > 0
                && (deltas.ContainsKey(connection.FromNodeId) || deltas.ContainsKey(connection.ToNodeId)))
            .Select(connection =>
            {
                var oldPoints = connection.Waypoints.ToArray();
                var moveFrom = deltas.TryGetValue(connection.FromNodeId, out var fromDelta);
                var moveTo = deltas.TryGetValue(connection.ToNodeId, out var toDelta);
                var newPoints = moveFrom && moveTo && NearlyEqual(fromDelta, toDelta)
                    ? oldPoints.Select(point => new WorkflowPoint(point.X + fromDelta.X, point.Y + fromDelta.Y)).ToArray()
                    : Array.Empty<WorkflowPoint>();
                return (Connection: connection, Old: oldPoints, New: newPoints);
            })
            .ToArray();
        Execute(new DesignerOperation(
            () =>
            {
                foreach (var change in changes) { change.Node.X = change.New.X; change.Node.Y = change.New.Y; }
                foreach (var change in waypointChanges) SetWaypoints(change.Connection, change.New);
            },
            () =>
            {
                foreach (var change in changes) { change.Node.X = change.Old.X; change.Node.Y = change.Old.Y; }
                foreach (var change in waypointChanges) SetWaypoints(change.Connection, change.Old);
            }));
        return true;
    }

    /// <summary>删除全部选中节点，并作为一次 Undo 操作。</summary>
    public bool RemoveSelectedNodes()
    {
        var selected = new HashSet<string>(_selectedNodeIds, StringComparer.Ordinal);
        if (selected.Count == 0)
            return false;
        var nodes = Document.Nodes
            .Select((node, index) => (Node: node, Index: index))
            .Where(item => selected.Contains(item.Node.Node.Id))
            .ToArray();
        var connections = Document.Connections
            .Select((connection, index) => (Connection: connection, Index: index))
            .Where(item => selected.Contains(item.Connection.FromNodeId) || selected.Contains(item.Connection.ToNodeId))
            .ToArray();
        var previousEntryNodeId = Document.EntryNodeId;
        var removesEntry = selected.Contains(previousEntryNodeId);
        Execute(new DesignerOperation(
            () =>
            {
                foreach (var item in connections.OrderByDescending(item => item.Index)) Document.Connections.Remove(item.Connection);
                foreach (var item in nodes.OrderByDescending(item => item.Index)) Document.Nodes.Remove(item.Node);
                if (removesEntry) Document.EntryNodeId = string.Empty;
            },
            () =>
            {
                foreach (var item in nodes.OrderBy(item => item.Index)) Document.Nodes.Insert(Math.Min(item.Index, Document.Nodes.Count), item.Node);
                foreach (var item in connections.OrderBy(item => item.Index)) Document.Connections.Insert(Math.Min(item.Index, Document.Connections.Count), item.Connection);
                if (removesEntry) Document.EntryNodeId = previousEntryNodeId;
            }));
        _selectedNodeIds.Clear();
        _selectedNodeId = null;
        RaiseChanged(WorkflowDesignerChangeKind.Selection);
        return true;
    }

    /// <summary>复制当前单选或框选节点，以及选中节点之间的内部连接。</summary>
    public bool CopySelection()
    {
        var selected = new HashSet<string>(_selectedNodeIds, StringComparer.Ordinal);
        if (selected.Count == 0 && _selectedNodeId is not null)
            selected.Add(_selectedNodeId);
        if (selected.Count == 0) return false;
        var clipboardDocument = new WorkflowDocument { Name = "Clipboard" };
        var clipboardCanvas = clipboardDocument;
        foreach (var node in Document.Nodes.Where(item => selected.Contains(item.Node.Id)))
            clipboardCanvas.Nodes.Add(node);
        foreach (var connection in Document.Connections.Where(item =>
                     selected.Contains(item.FromNodeId) && selected.Contains(item.ToNodeId)))
        {
            clipboardCanvas.Connections.Add(connection);
        }
        clipboardDocument.EntryNodeId = clipboardCanvas.Nodes[0].Node.Id;
        var json = new WorkflowDocumentJsonStore(Catalog).Serialize(clipboardDocument);
        lock (ClipboardSync)
        {
            s_clipboardJson = json;
            s_clipboardPasteCount = 0;
        }
        return true;
    }

    /// <summary>粘贴最近复制的节点，并将整组内容偏移一个栅格。</summary>
    public IReadOnlyList<WorkflowCanvasNode> PasteSelection()
    {
        string? json;
        int pasteCount;
        lock (ClipboardSync)
        {
            json = s_clipboardJson;
            pasteCount = ++s_clipboardPasteCount;
        }
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<WorkflowCanvasNode>();
        var source = new WorkflowDocumentJsonStore(Catalog).Deserialize(json).Document;
        var offset = 24d * pasteCount;
        var reserved = new HashSet<string>(Document.Nodes.Select(item => item.Node.Id), StringComparer.Ordinal);
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in source.Nodes)
        {
            var oldId = node.Node.Id;
            var newId = CreateUniqueNodeId(node.Node.NodeType, reserved);
            reserved.Add(newId);
            idMap[oldId] = newId;
            node.Node.Id = newId;
            // 粘贴产生的是新的逻辑脚本，必须重新生成标识，避免两个节点共享热版本槽。
            if (node.Node is IWorkflowScriptNode scriptNode)
                scriptNode.ScriptId = Guid.NewGuid().ToString("N");
            node.X += offset;
            node.Y += offset;
        }
        foreach (var connection in source.Connections)
        {
            connection.FromNodeId = idMap[connection.FromNodeId];
            connection.ToNodeId = idMap[connection.ToNodeId];
            for (var index = 0; index < connection.Waypoints.Count; index++)
            {
                var point = connection.Waypoints[index];
                connection.Waypoints[index] = new WorkflowPoint(point.X + offset, point.Y + offset);
            }
        }
        var nodes = source.Nodes.ToArray();
        var connections = source.Connections.ToArray();
        Execute(new DesignerOperation(
            () =>
            {
                foreach (var node in nodes) Document.Nodes.Add(node);
                foreach (var connection in connections) Document.Connections.Add(connection);
            },
            () =>
            {
                foreach (var connection in connections) Document.Connections.Remove(connection);
                foreach (var node in nodes) Document.Nodes.Remove(node);
            }));
        SelectNodes(nodes.Select(item => item.Node.Id));
        return nodes;
    }

    /// <summary>
    /// 按指定方式对齐选中节点。对齐后会叠在一起的节点（例如同一行的节点做水平居中）沿另一个方向按原来的先后依次让开，
    /// 间距 1 格，让开后的位置对齐栅格。
    /// </summary>
    /// <param name="alignment">对齐方式。</param>
    public bool AlignSelectedNodes(WorkflowNodeAlignment alignment)
    {
        var nodes = Document.Nodes.Where(item => _selectedNodeIds.Contains(item.Node.Id)).ToArray();
        if (nodes.Length < 2)
            return false;
        var left = nodes.Min(node => node.X);
        var right = nodes.Max(node => node.X + node.Width);
        var top = nodes.Min(node => node.Y);
        var bottom = nodes.Max(node => node.Y + node.Height);
        var centerX = WorkflowDesignerGeometry.SnapToGrid((left + right) / 2);
        var centerY = WorkflowDesignerGeometry.SnapToGrid((top + bottom) / 2);
        var positions = nodes.ToDictionary(
            node => node.Node.Id,
            node => alignment switch
            {
                WorkflowNodeAlignment.Left => new WorkflowPoint(left, node.Y),
                WorkflowNodeAlignment.Right => new WorkflowPoint(right - node.Width, node.Y),
                WorkflowNodeAlignment.Top => new WorkflowPoint(node.X, top),
                WorkflowNodeAlignment.Bottom => new WorkflowPoint(node.X, bottom - node.Height),
                WorkflowNodeAlignment.HorizontalCenter => new WorkflowPoint(centerX - node.Width / 2, node.Y),
                WorkflowNodeAlignment.VerticalCenter => new WorkflowPoint(node.X, centerY - node.Height / 2),
                _ => throw new NotSupportedException($"不支持的对齐方式：{alignment}。")
            },
            StringComparer.Ordinal);
        // 左、右、水平居中改的是 X，叠住时沿 Y 让开；上、下、垂直居中反过来。
        var alongY = alignment is WorkflowNodeAlignment.Left or WorkflowNodeAlignment.Right or WorkflowNodeAlignment.HorizontalCenter;
        var gap = WorkflowDesignerGeometry.GridSize;
        var placed = new List<WorkflowDesignerRect>();
        foreach (var node in nodes.OrderBy(node => alongY ? node.Y : node.X).ThenBy(node => alongY ? node.X : node.Y))
        {
            var point = positions[node.Node.Id];
            var rect = new WorkflowDesignerRect(point.X, point.Y, node.Width, node.Height);
            bool Overlaps(WorkflowDesignerRect other) => alongY
                ? rect.X < other.X + other.Width && other.X < rect.X + rect.Width && rect.Y < other.Y + other.Height + gap
                : rect.Y < other.Y + other.Height && other.Y < rect.Y + rect.Height && rect.X < other.X + other.Width + gap;
            while (placed.FirstOrDefault(Overlaps) is { Width: > 0 } blocker)
                rect = alongY
                    ? rect with { Y = SnapUp(blocker.Y + blocker.Height + gap) }
                    : rect with { X = SnapUp(blocker.X + blocker.Width + gap) };
            positions[node.Node.Id] = new WorkflowPoint(rect.X, rect.Y);
            placed.Add(rect);
        }
        return MoveNodes(positions);
    }

    private static double SnapUp(double value) => Math.Ceiling(value / WorkflowDesignerGeometry.GridSize - 1e-9) * WorkflowDesignerGeometry.GridSize;

    /// <summary>在首尾节点之间等距分布选中节点；中间节点的位置对齐栅格。</summary>
    /// <param name="distribution">分布方向。</param>
    public bool DistributeSelectedNodes(WorkflowNodeDistribution distribution)
    {
        var nodes = Document.Nodes.Where(item => _selectedNodeIds.Contains(item.Node.Id)).ToArray();
        if (nodes.Length < 3)
            return false;
        var positions = nodes.ToDictionary(node => node.Node.Id, node => new WorkflowPoint(node.X, node.Y), StringComparer.Ordinal);
        var snap = WorkflowDesignerGeometry.SnapToGrid;
        if (distribution == WorkflowNodeDistribution.Horizontal)
        {
            var ordered = nodes.OrderBy(node => node.X + node.Width / 2).ToArray();
            var first = ordered[0].X + ordered[0].Width / 2;
            var last = ordered[^1].X + ordered[^1].Width / 2;
            for (var index = 1; index < ordered.Length - 1; index++)
                positions[ordered[index].Node.Id] = new WorkflowPoint(snap(first + (last - first) * index / (ordered.Length - 1) - ordered[index].Width / 2), ordered[index].Y);
        }
        else
        {
            var ordered = nodes.OrderBy(node => node.Y + node.Height / 2).ToArray();
            var first = ordered[0].Y + ordered[0].Height / 2;
            var last = ordered[^1].Y + ordered[^1].Height / 2;
            for (var index = 1; index < ordered.Length - 1; index++)
                positions[ordered[index].Node.Id] = new WorkflowPoint(ordered[index].X, snap(first + (last - first) * index / (ordered.Length - 1) - ordered[index].Height / 2));
        }
        return MoveNodes(positions);
    }

    /// <summary>
    /// 自动布局：按连线走向分层，紧凑排列。
    /// <list type="bullet">
    /// <item>走向看连线从哪条边出：多数从下边出就自上而下分层，否则从左到右。</item>
    /// <item>从入口节点开始按输出端口的声明顺序深度优先走一遍（例如循环节点先走“循环体”再走“完成”）；
    /// 指回正在走的路径上的连线（循环回边）不参与分层，所以循环体不会被拉成一长排。</item>
    /// <item>每个节点放在所有前驱的下一层（最长路径）；横向让输入端口对准最先走到它的前驱的输出端口，连线是直线；
    /// 同一层重叠就往后让 2 格。层间 3 格，整体保持原来的左上角位置，层的位置对齐栅格。</item>
    /// </list>
    /// </summary>
    public bool AutoLayout()
    {
        if (Document.Nodes.Count == 0)
            return false;
        var nodes = Document.Nodes.ToDictionary(item => item.Node.Id, StringComparer.Ordinal);
        var outgoing = nodes.Keys.ToDictionary(id => id, id =>
        {
            var ports = GetDeclaredPorts(id, WorkflowPortDirection.Output).Select(port => port.Key).ToList();
            return Document.Connections
                .Where(connection => connection.FromNodeId == id && nodes.ContainsKey(connection.ToNodeId) && connection.ToNodeId != id)
                .OrderBy(connection => ports.IndexOf(connection.FromPort) is var index && index >= 0 ? index : int.MaxValue)
                .ToArray();
        }, StringComparer.Ordinal);

        // 深度优先：记下发现顺序、第一个走到它的前驱、回边。
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var discovery = new Dictionary<string, int>(StringComparer.Ordinal);
        var parent = new Dictionary<string, string>(StringComparer.Ordinal);
        var back = new HashSet<WorkflowConnectionModel>();
        var postOrder = new List<string>();
        var componentRoots = new List<string>();
        void Visit(string id)
        {
            state[id] = 1;
            discovery[id] = discovery.Count;
            foreach (var connection in outgoing[id])
            {
                var target = connection.ToNodeId;
                switch (state.GetValueOrDefault(target))
                {
                    case 1:
                        back.Add(connection);
                        break;
                    case 0:
                        parent[target] = id;
                        Visit(target);
                        break;
                }
            }
            state[id] = 2;
            postOrder.Add(id);
        }
        var hasIncoming = new HashSet<string>(Document.Connections.Where(connection => connection.FromNodeId != connection.ToNodeId).Select(connection => connection.ToNodeId), StringComparer.Ordinal);
        var roots = new[] { Document.EntryNodeId }
            .Concat(Document.Nodes.Where(item => !hasIncoming.Contains(item.Node.Id)).Select(item => item.Node.Id))
            .Concat(Document.Nodes.Select(item => item.Node.Id));
        foreach (var root in roots)
        {
            if (root is null || !nodes.ContainsKey(root) || state.ContainsKey(root)) continue;
            componentRoots.Add(root);
            Visit(root);
        }

        // 最长路径分层（不算回边）。
        var layer = nodes.Keys.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        for (var index = postOrder.Count - 1; index >= 0; index--)
        {
            var id = postOrder[index];
            foreach (var connection in outgoing[id])
                if (!back.Contains(connection))
                    layer[connection.ToNodeId] = Math.Max(layer[connection.ToNodeId], layer[id] + 1);
        }

        // 走向：连线多数从下边出就自上而下分层，否则从左到右。
        var sides = Document.Connections.Where(connection => !back.Contains(connection) && nodes.ContainsKey(connection.FromNodeId))
            .Select(connection => connection.FromSide
                ?? WorkflowDesignerInteraction.FindPortSide(this, connection.FromNodeId, connection.FromPort, WorkflowPortDirection.Output))
            .ToArray();
        var vertical = sides.Count(side => side is WorkflowPortSide.Bottom or WorkflowPortSide.Top)
            > sides.Count(side => side is WorkflowPortSide.Right or WorkflowPortSide.Left);
        double Main(WorkflowCanvasNode node) => vertical ? node.Height : node.Width;
        double Cross(WorkflowCanvasNode node) => vertical ? node.Width : node.Height;
        // 端口在节点上沿横向（自上而下时是 X，从左到右时是 Y）的位置，用画布单位。
        double PortOffset(string nodeId, string port, WorkflowPortDirection direction, WorkflowPortSide? side)
        {
            var node = nodes[nodeId];
            var rect = WorkflowDesignerGeometry.GetNodeScreenRect(this, node);
            return WorkflowDesignerInteraction.FindPortPoint(this, nodeId, port, direction, side) is { } point
                ? (vertical ? point.X - rect.X : point.Y - rect.Y) / Zoom
                : Cross(node) / 2;
        }

        // 横向位置：一层一层排，每个节点让自己的输入端口对准第一个走到它的前驱的输出端口（连线走直线）；
        // 同一层按想要的位置从前往后排，重叠就往后让，间距 2 格。不连通的部分接在已排部分的后面。
        var grid = WorkflowDesignerGeometry.GridSize;
        var crossGap = grid * 2;
        var cross = new Dictionary<string, double>(StringComparer.Ordinal);
        var crossEnd = double.NegativeInfinity;
        foreach (var group in nodes.Keys.GroupBy(id => layer[id]).OrderBy(group => group.Key))
        {
            var wanted = group.Select(id =>
            {
                var tree = parent.TryGetValue(id, out var from)
                    ? outgoing[from].FirstOrDefault(connection => connection.ToNodeId == id && !back.Contains(connection))
                    : null;
                double? desired = tree is null || !cross.TryGetValue(tree.FromNodeId, out var parentCross)
                    ? null
                    : parentCross + PortOffset(tree.FromNodeId, tree.FromPort, WorkflowPortDirection.Output, tree.FromSide)
                      - PortOffset(id, tree.ToPort, WorkflowPortDirection.Input, tree.ToSide);
                return (Id: id, Desired: desired);
            }).ToArray();
            var previousEnd = double.NegativeInfinity;
            foreach (var item in wanted.OrderBy(item => item.Desired ?? double.MaxValue).ThenBy(item => discovery[item.Id]))
            {
                var start = item.Desired ?? (double.IsNegativeInfinity(crossEnd) ? 0 : SnapUp(crossEnd + crossGap));
                if (start < previousEnd + crossGap) start = SnapUp(previousEnd + crossGap);
                cross[item.Id] = start;
                previousEnd = start + Cross(nodes[item.Id]);
                crossEnd = Math.Max(crossEnd, previousEnd);
            }
        }

        // 纵向：每层占这一层最大的节点尺寸，层间 3 格；整体保持原来的左上角位置。
        const double mainGap = WorkflowDesignerGeometry.GridSize * 3;
        var bandSize = nodes.Values.GroupBy(node => layer[node.Node.Id]).ToDictionary(group => group.Key, group => group.Max(Main));
        double BandOffset(int index) => Enumerable.Range(0, index).Sum(item => bandSize.TryGetValue(item, out var size) ? size + mainGap : 0);
        // 整体平移时保持栅格相位：对齐端口的节点可能不在整格上，平移整数格不破坏对齐。
        var shift = Math.Floor(cross.Values.Min() / grid) * grid;
        var originX = WorkflowDesignerGeometry.SnapToGrid(nodes.Values.Min(node => node.X));
        var originY = WorkflowDesignerGeometry.SnapToGrid(nodes.Values.Min(node => node.Y));
        var positions = nodes.Values.ToDictionary(
            node => node.Node.Id,
            node =>
            {
                var main = WorkflowDesignerGeometry.SnapToGrid(BandOffset(layer[node.Node.Id]));
                var side = cross[node.Node.Id] - shift;
                return vertical
                    ? new WorkflowPoint(originX + side, originY + main)
                    : new WorkflowPoint(originX + main, originY + side);
            },
            StringComparer.Ordinal);
        return MoveNodes(positions);
    }

    /// <summary>创建经过端口方向、基数和重复检查的连接。</summary>
    /// <param name="fromNodeId">源节点标识。</param>
    /// <param name="fromPort">源输出端口键。</param>
    /// <param name="toNodeId">目标节点标识。</param>
    /// <param name="toPort">目标输入端口键。</param>
    /// <param name="fromSide">源连接端点所在边。</param>
    /// <param name="toSide">目标连接端点所在边。</param>
    public WorkflowConnectionModel Connect(
        string fromNodeId,
        string fromPort,
        string toNodeId,
        string toPort = WorkflowPorts.Input,
        WorkflowPortSide? fromSide = null,
        WorkflowPortSide? toSide = null)
    {
        if (fromNodeId == toNodeId)
            throw new InvalidOperationException("当前编辑器不允许节点连接到自身。");
        var source = GetCanvasNodeOrThrow(fromNodeId);
        var target = GetCanvasNodeOrThrow(toNodeId);
        var sourcePort = GetPortOrThrow(source.Node, fromPort, WorkflowPortDirection.Output);
        var targetPort = GetPortOrThrow(target.Node, toPort, WorkflowPortDirection.Input);
        if (Document.Connections.Any(connection =>
                connection.FromNodeId == fromNodeId && connection.FromPort == fromPort
                && connection.ToNodeId == toNodeId && connection.ToPort == toPort))
        {
            throw new InvalidOperationException("该连接已经存在。");
        }
        var sourceCount = Document.Connections.Count(connection =>
            connection.State == WorkflowConnectionState.Active
            && connection.FromNodeId == fromNodeId && connection.FromPort == fromPort);
        var targetCount = Document.Connections.Count(connection =>
            connection.State == WorkflowConnectionState.Active
            && connection.ToNodeId == toNodeId && connection.ToPort == toPort);
        if (sourceCount >= sourcePort.MaxConnections)
            throw new InvalidOperationException($"输出端口 {fromNodeId}:{fromPort} 已达到连接上限。");
        if (targetCount >= targetPort.MaxConnections)
            throw new InvalidOperationException($"输入端口 {toNodeId}:{toPort} 已达到连接上限。");

        var connection = new WorkflowConnectionModel
        {
            FromNodeId = fromNodeId,
            FromPort = fromPort,
            ToNodeId = toNodeId,
            ToPort = toPort,
            FromSide = fromSide,
            ToSide = toSide
        };
        Execute(new DesignerOperation(
            () => Document.Connections.Add(connection),
            () => Document.Connections.Remove(connection)));
        return connection;
    }

    /// <summary>在连接中追加手工路径点。</summary>
    /// <param name="connection">目标连接。</param>
    /// <param name="point">目标坐标。</param>
    public void AddConnectionWaypoint(WorkflowConnectionModel connection, WorkflowPoint point)
    {
        ValidateConnection(connection);
        var before = connection.Waypoints.ToArray();
        var after = NormalizeWaypoints(before.Append(SnapPoint(point)));
        Execute(new DesignerOperation(
            () => SetWaypoints(connection, after),
            () => SetWaypoints(connection, before)));
        SelectConnection(connection);
    }

    /// <summary>移动一个手工路径点。</summary>
    /// <param name="connection">目标连接。</param>
    /// <param name="index">目标元素索引。</param>
    /// <param name="point">目标坐标。</param>
    public bool MoveConnectionWaypoint(
        WorkflowConnectionModel connection,
        int index,
        WorkflowPoint point)
    {
        ValidateConnection(connection);
        if (index < 0 || index >= connection.Waypoints.Count)
            return false;
        var before = connection.Waypoints.ToArray();
        if (before[index] == point)
            return false;
        var changed = before.ToArray();
        changed[index] = SnapPoint(point);
        var after = NormalizeWaypoints(changed);
        Execute(new DesignerOperation(
            () => SetWaypoints(connection, after),
            () => SetWaypoints(connection, before)));
        SelectConnection(connection);
        return true;
    }

    /// <summary>删除一个手工路径点。</summary>
    /// <param name="connection">目标连接。</param>
    /// <param name="index">目标元素索引。</param>
    public bool RemoveConnectionWaypoint(WorkflowConnectionModel connection, int index)
    {
        ValidateConnection(connection);
        if (index < 0 || index >= connection.Waypoints.Count)
            return false;
        var before = connection.Waypoints.ToArray();
        var after = NormalizeWaypoints(before.Where((_, itemIndex) => itemIndex != index));
        Execute(new DesignerOperation(
            () => SetWaypoints(connection, after),
            () => SetWaypoints(connection, before)));
        SelectConnection(connection);
        return true;
    }

    /// <summary>设置连线标签沿路径的位置，并记录一次可撤销操作。</summary>
    /// <param name="connection">目标连接。</param>
    /// <param name="position">目标坐标或相对位置。</param>
    public bool SetConnectionLabelPosition(WorkflowConnectionModel connection, double position)
    {
        ValidateConnection(connection);
        var normalized = Polyfill.Clamp(position, 0.05, 0.95);
        if (Math.Abs(connection.LabelPosition - normalized) < 0.0001)
            return false;
        var old = connection.LabelPosition;
        Execute(new DesignerOperation(
            () => connection.LabelPosition = normalized,
            () => connection.LabelPosition = old));
        return true;
    }

    /// <summary>设置连线备注（只用于显示），空白表示清除；记录一次可撤销操作。</summary>
    /// <param name="connection">目标连接。</param><param name="note">备注，最多 64 字。</param>
    public bool SetConnectionNote(WorkflowConnectionModel connection, string? note)
    {
        ValidateConnection(connection);
        var value = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (value?.Length > 64) throw new ArgumentException("连线备注最多 64 个字。", nameof(note));
        if (string.Equals(connection.Note, value, StringComparison.Ordinal)) return false;
        var old = connection.Note;
        Execute(new DesignerOperation(() => connection.Note = value, () => connection.Note = old));
        return true;
    }

    /// <summary>启用或停用并行分支连线；停用的分支不派发，汇聚节点只等启用的分支。记录一次可撤销操作。</summary>
    /// <param name="connection">并行节点 Branch 端口的连线。</param><param name="enabled">是否启用。</param>
    public bool SetConnectionEnabled(WorkflowConnectionModel connection, bool enabled)
    {
        ValidateConnection(connection);
        if (connection.Enabled == enabled) return false;
        if (!WorkflowDesignerInteraction.CanDisableConnection(this, connection))
            throw new InvalidOperationException("只有并行节点的分支连线可以停用。");
        Execute(new DesignerOperation(() => connection.Enabled = enabled, () => connection.Enabled = !enabled));
        return true;
    }

    /// <summary>删除连接。</summary>
    /// <param name="connection">目标连接。</param>
    public bool RemoveConnection(WorkflowConnectionModel connection)
    {
        Guard.NotNull(connection);
        var index = Document.Connections.IndexOf(connection);
        if (index < 0)
            return false;
        Execute(new DesignerOperation(
            () => Document.Connections.Remove(connection),
            () => Document.Connections.Insert(Math.Min(index, Document.Connections.Count), connection)));
        if (ReferenceEquals(_selectedConnection, connection))
            SelectConnection(null);
        return true;
    }

    /// <summary>设置缩放和平移视口。</summary>
    /// <param name="zoom">缩放比例。</param>
    /// <param name="panX">水平平移量。</param>
    /// <param name="panY">垂直平移量。</param>
    public void SetViewport(double zoom, double panX, double panY)
    {
        var normalizedZoom = Polyfill.Clamp(zoom, 0.25, 2.5);
        if (Zoom.Equals(normalizedZoom) && PanX.Equals(panX) && PanY.Equals(panY))
            return;
        Zoom = normalizedZoom;
        PanX = panX;
        PanY = panY;
        RaiseChanged(WorkflowDesignerChangeKind.Viewport);
    }

    /// <summary>适合画布时允许的最大缩放；画布文字按像素随缩放变化，放大时与卡片保持比例。</summary>
    public const double MaximumFitZoom = 2.5;

    /// <summary>调整视口，使全部节点适合指定屏幕区域；最多放大到 <see cref="MaximumFitZoom"/>。</summary>
    /// <param name="viewportWidth">视口宽度。</param>
    /// <param name="viewportHeight">视口高度。</param>
    /// <param name="padding">内容与视口边缘的预留距离。</param>
    public void FitToView(double viewportWidth, double viewportHeight, double padding = 48)
    {
        if (viewportWidth <= 0 || viewportHeight <= 0 || Document.Nodes.Count == 0)
            return;
        var bounds = GetDisplayBounds()!.Value;
        var left = bounds.X;
        var top = bounds.Y;
        var right = bounds.X + bounds.Width;
        var bottom = bounds.Y + bounds.Height;
        var contentWidth = Math.Max(1, right - left);
        var contentHeight = Math.Max(1, bottom - top);
        var zoom = Polyfill.Clamp(
            Math.Min(
                Math.Max(1, viewportWidth - padding * 2) / contentWidth,
                Math.Max(1, viewportHeight - padding * 2) / contentHeight),
            0.25,
            MaximumFitZoom);
        var panX = (viewportWidth - contentWidth * zoom) / 2 - left * zoom;
        var panY = (viewportHeight - contentHeight * zoom) / 2 - top * zoom;
        SetViewport(zoom, panX, panY);
    }

    /// <summary>整体替换连接折线路径点，并加入 Undo/Redo。</summary>
    /// <param name="connection">目标连接。</param>
    /// <param name="waypoints">新的连接拐点集合。</param>
    public void ReplaceConnectionWaypoints(
        WorkflowConnectionModel connection,
        IEnumerable<WorkflowPoint> waypoints)
    {
        ValidateConnection(connection);
        Guard.NotNull(waypoints);
        var before = connection.Waypoints.ToArray();
        var after = NormalizeWaypoints(waypoints.Select(SnapPoint));
        Execute(new DesignerOperation(
            () => SetWaypoints(connection, after),
            () => SetWaypoints(connection, before)));
    }

    /// <summary>
    /// 提交一次节点配置事务。节点全部字段、派生显示尺寸和连接有效性作为一个 Undo/Redo 操作提交。
    /// </summary>
    /// <param name="nodeId">要修改的节点 ID。</param>
    /// <param name="change">针对现有节点实例执行的配置修改。</param>
    /// <param name="hiddenOutputPorts">可选的设计器隐藏端口集合；为空时保持现状。</param>
    public void ExecuteNodeConfigurationChange(
        string nodeId,
        Action<IWorkflowNodeModel> change,
        IReadOnlyCollection<string>? hiddenOutputPorts = null)
    {
        Guard.NotNull(change);
        var canvasNode = GetCanvasNodeOrThrow(nodeId);
        var before = CaptureConfigurationState(canvasNode);
        var ports = CapturePortPoints(nodeId);
        ConfigurationState after;
        IReadOnlyList<WaypointChange> waypoints;
        try
        {
            change(canvasNode.Node);
            if (hiddenOutputPorts is not null)
            {
                canvasNode.HiddenOutputPorts.Clear();
                foreach (var portKey in hiddenOutputPorts)
                    canvasNode.HiddenOutputPorts.Add(portKey);
            }
            EnsureNodeDisplaySize(canvasNode);
            RefreshConnectionStates();
            after = CaptureConfigurationState(canvasNode);
            waypoints = RealignWaypoints(ports);
        }
        catch
        {
            ApplyConfigurationState(canvasNode, before);
            throw;
        }

        ApplyConfigurationState(canvasNode, before);
        Execute(new DesignerOperation(
            () =>
            {
                ApplyConfigurationState(canvasNode, after);
                foreach (var change in waypoints) SetWaypoints(change.Connection, change.After);
            },
            () =>
            {
                ApplyConfigurationState(canvasNode, before);
                foreach (var change in waypoints) SetWaypoints(change.Connection, change.Before);
            }));
    }

    /// <summary>
    /// 刷新派生显示状态但不创建历史记录。正式属性编辑应调用
    /// <see cref="ExecuteNodeConfigurationChange"/>。
    /// </summary>
    public void NotifyNodeConfigurationChanged()
    {
        foreach (var node in Document.Nodes)
            EnsureNodeDisplaySize(node);
        RefreshConnectionStates();
        RaiseChanged(WorkflowDesignerChangeKind.Document);
    }

    /// <summary>设置节点实例的端口边，并加入 Undo/Redo。</summary>
    /// <param name="nodeId">节点标识。</param>
    /// <param name="direction">端口方向或路径方向。</param>
    /// <param name="portKey">端口键。</param>
    /// <param name="side">端口所在边。</param>
    public void SetPortSide(
        string nodeId,
        WorkflowPortDirection direction,
        string portKey,
        WorkflowPortSide side)
    {
        var node = GetCanvasNodeOrThrow(nodeId);
        var port = GetPorts(nodeId, direction).FirstOrDefault(item => item.Key == portKey)
            ?? throw new KeyNotFoundException($"节点 {nodeId} 不存在端口 {direction}:{portKey}。");
        var key = $"{direction}:{portKey}";
        var hadOverride = node.PortSides.TryGetValue(key, out var oldOverride);
        var oldSide = node.GetPortSide(port);
        if (oldSide == side)
            return;
        var affectedConnections = Document.Connections
            .Where(connection => direction == WorkflowPortDirection.Output
                ? connection.FromNodeId == nodeId && connection.FromPort == portKey
                  && (connection.FromSide ?? oldSide) == oldSide
                : connection.ToNodeId == nodeId && connection.ToPort == portKey
                  && (connection.ToSide ?? oldSide) == oldSide)
            .Select(connection => (
                Connection: connection,
                OldSide: direction == WorkflowPortDirection.Output ? connection.FromSide : connection.ToSide))
            .ToArray();
        Execute(new DesignerOperation(
            () =>
            {
                node.SetPortSide(direction, portKey, side);
                foreach (var item in affectedConnections)
                {
                    if (direction == WorkflowPortDirection.Output) item.Connection.FromSide = side;
                    else item.Connection.ToSide = side;
                }
                EnsureNodeDisplaySize(node);
            },
            () =>
            {
                if (hadOverride) node.SetPortSide(direction, portKey, oldOverride);
                else node.PortSides.Remove(key);
                foreach (var item in affectedConnections)
                {
                    if (direction == WorkflowPortDirection.Output) item.Connection.FromSide = item.OldSide;
                    else item.Connection.ToSide = item.OldSide;
                }
                EnsureNodeDisplaySize(node);
            }));
    }

    /// <summary>更新运行时覆盖层。</summary>
    /// <param name="snapshot">运行时快照。</param>
    public void SetRuntimeSnapshot(WorkflowRuntimeSnapshot? snapshot)
    {
        _runtimeSnapshot = snapshot;
        RaiseChanged(WorkflowDesignerChangeKind.Runtime);
    }

    /// <summary>
    /// 宿主提供的最近一次节点输出查询，由运行绑定在应用快照时设置；未接入运行时为空。
    /// </summary>
    public Func<string, WorkflowNodeOutput?>? NodeOutputProvider { get; set; }

    /// <summary>运行入口：合并轨迹、单独运行节点和运行控制；由运行绑定或父画布设置，未接入运行时为空。</summary>
    public IWorkflowDesignerRuntime? Runtime { get; set; }

    /// <summary>本画布在运行中的位置：从运行的根画布起经过的复合节点 ID；根画布为空。</summary>
    public IReadOnlyList<string> RuntimePath { get; set; } = Array.Empty<string>();

    /// <summary>
    /// 按运行标识查询节点最近输出（运行标识, 节点标识）；子画布的快照属于子运行，据此读取子流程、循环块内部节点的输出。
    /// 设置后优先于 <see cref="NodeOutputProvider"/>。
    /// </summary>
    public Func<Guid, string, WorkflowNodeOutput?>? RunNodeOutputProvider { get; set; }

    /// <summary>获取节点在当前运行快照所属运行中的最近一次输出；不属于本画布当前运行的输出不会返回。</summary>
    /// <param name="nodeId">节点标识。</param>
    public WorkflowNodeOutput? GetLatestNodeOutput(string nodeId)
    {
        if (_runtimeSnapshot is not { } snapshot) return null;
        var output = RunNodeOutputProvider is { } byRun ? byRun(snapshot.RunId, nodeId) : NodeOutputProvider?.Invoke(nodeId);
        return output is not null && output.RunId == snapshot.RunId ? output : null;
    }

    /// <summary>获取画布节点显示的图标：节点定义声明的图标优先，其次按节点类型和分类选择。</summary>
    /// <param name="node">节点模型。</param>
    public WorkflowNodeIcon GetNodeIcon(IWorkflowNodeModel node)
    {
        Guard.NotNull(node);
        var descriptor = Catalog.TryGet(node.NodeType, out var found) ? found : null;
        return WorkflowNodeIcons.Resolve(node.NodeType, descriptor?.Category, descriptor?.Icon);
    }

    /// <summary>获取节点最近运行状态。</summary>
    /// <param name="nodeId">节点标识。</param>
    public E_NodeState GetNodeState(string nodeId) =>
        GetNodeRuntimeInfo(nodeId)?.State ?? E_NodeState.Idle;

    /// <summary>
    /// 获取节点的显示状态：流程暂停时正在执行的节点显示为暂停，被取消的节点显示为停止（同为黄色），其余与运行状态一一对应。
    /// </summary>
    /// <param name="nodeId">节点标识。</param>
    public WorkflowNodeVisualState GetNodeVisualState(string nodeId) => GetNodeState(nodeId) switch
    {
        E_NodeState.Running when _runtimeSnapshot?.ExecutionState == E_WorkflowExecutionState.Paused => WorkflowNodeVisualState.Paused,
        E_NodeState.Running => WorkflowNodeVisualState.Running,
        E_NodeState.Canceled => WorkflowNodeVisualState.Paused,
        E_NodeState.Completed => WorkflowNodeVisualState.Completed,
        E_NodeState.Failed => WorkflowNodeVisualState.Failed,
        _ => WorkflowNodeVisualState.Idle
    };

    /// <summary>获取节点最近一次执行的运行信息。</summary>
    /// <param name="nodeId">节点标识。</param>
    public WorkflowNodeRuntimeInfo? GetNodeRuntimeInfo(string nodeId) =>
        _runtimeSnapshot?.Nodes.TryGetValue(nodeId, out var info) == true ? info : null;

    /// <summary>获取当前停留在指定节点的活动 Token ID。</summary>
    /// <param name="nodeId">节点标识。</param>
    public IReadOnlyList<long> GetActiveTokenIds(string nodeId) =>
        _runtimeSnapshot?.ActiveTokens.Values
            .Where(token => string.Equals(token.CurrentNodeId, nodeId, StringComparison.Ordinal))
            .Select(token => token.TokenId)
            .OrderBy(id => id)
            .ToArray() ?? Array.Empty<long>();

    /// <summary>显式规范化当前文档布局，并作为一个可撤销操作提交。</summary>
    /// <returns>至少一个节点尺寸、位置或连接路径发生变化时返回 true。</returns>
    public bool NormalizeLayout()
    {
        var beforeNodes = Document.Nodes.ToDictionary(
            item => item.Node.Id,
            item => new NodeLayoutState(item.X, item.Y, item.Width, item.Height),
            StringComparer.Ordinal);
        var beforeRoutes = Document.Connections.ToDictionary(
            connection => connection,
            connection => connection.Waypoints.ToArray());

        foreach (var node in Document.Nodes)
        {
            EnsureNodeDisplaySize(node);
            var position = SnapNodePosition(node, new WorkflowPoint(node.X, node.Y));
            node.X = position.X;
            node.Y = position.Y;
        }
        foreach (var connection in Document.Connections)
            SetWaypoints(connection, NormalizeWaypoints(connection.Waypoints));

        var afterNodes = Document.Nodes.ToDictionary(
            item => item.Node.Id,
            item => new NodeLayoutState(item.X, item.Y, item.Width, item.Height),
            StringComparer.Ordinal);
        var afterRoutes = Document.Connections.ToDictionary(
            connection => connection,
            connection => connection.Waypoints.ToArray());
        var changed = beforeNodes.Any(pair => !afterNodes.TryGetValue(pair.Key, out var value) || value != pair.Value)
            || beforeRoutes.Any(pair => !pair.Value.SequenceEqual(afterRoutes[pair.Key]));
        RestoreLayout(beforeNodes, beforeRoutes);
        if (!changed)
            return false;

        Execute(new DesignerOperation(
            () => RestoreLayout(afterNodes, afterRoutes),
            () => RestoreLayout(beforeNodes, beforeRoutes)));
        return true;
    }

    /// <summary>执行由专用属性编辑器提供的可撤销文档操作。</summary>
    /// <param name="execute">执行文档修改的委托。</param>
    /// <param name="undo">撤销文档修改的委托。</param>
    public void ExecuteDocumentOperation(Action execute, Action undo)
    {
        Guard.NotNull(execute);
        Guard.NotNull(undo);
        Execute(new DesignerOperation(execute, undo));
    }

    /// <summary>撤销最近一次文档操作。</summary>
    public bool Undo()
    {
        if (_owner is not null) return UndoOwner.Undo();
        if (!_undo.TryPop(out var operation))
            return false;
        operation.Undo();
        _redo.Push(operation);
        RaiseChanged(WorkflowDesignerChangeKind.Document);
        return true;
    }

    /// <summary>重做最近一次撤销操作。</summary>
    public bool Redo()
    {
        if (_owner is not null) return UndoOwner.Redo();
        if (!_redo.TryPop(out var operation))
            return false;
        operation.Do();
        _undo.Push(operation);
        RaiseChanged(WorkflowDesignerChangeKind.Document);
        return true;
    }

    /// <summary>获取节点指定方向且在设计器中启用的端口。</summary>
    /// <param name="nodeId">节点标识。</param>
    /// <param name="direction">端口方向或路径方向。</param>
    public IReadOnlyList<WorkflowPortDescriptor> GetPorts(string nodeId, WorkflowPortDirection direction)
    {
        var canvasNode = GetCanvasNodeOrThrow(nodeId);
        return GetDeclaredPorts(nodeId, direction)
            .Where(port => direction != WorkflowPortDirection.Output || IsOutputPortShown(canvasNode, port))
            .ToArray();
    }

    /// <summary>
    /// 输出端口是否显示在节点上：未隐藏；或是默认不显示的端口（如失败出口）、用户没有显式隐藏且已有从它引出的连线。
    /// 用户显式隐藏的端口即使有连线也不显示（连线保留，只是布局隐藏）。
    /// </summary>
    /// <param name="node">画布节点。</param><param name="port">输出端口。</param>
    public bool IsOutputPortShown(WorkflowCanvasNode node, WorkflowPortDescriptor port) =>
        !node.IsOutputPortHidden(port) || port.HiddenByDefault && !node.HiddenOutputPorts.Contains(port.Key) && Document.Connections.Any(connection =>
            string.Equals(connection.FromNodeId, node.Node.Id, StringComparison.Ordinal)
            && string.Equals(connection.FromPort, port.Key, StringComparison.Ordinal));

    /// <summary>获取节点声明的全部端口，包括在设计器中禁用的输出端口。</summary>
    /// <param name="nodeId">节点标识。</param>
    /// <param name="direction">端口方向或路径方向。</param>
    public IReadOnlyList<WorkflowPortDescriptor> GetDeclaredPorts(string nodeId, WorkflowPortDirection direction)
    {
        var node = GetCanvasNodeOrThrow(nodeId).Node;
        return Catalog.TryGet(node.NodeType, out var descriptor)
            ? descriptor!.GetPorts(node).Where(port => port.Direction == direction).ToArray()
            : Array.Empty<WorkflowPortDescriptor>();
    }

    /// <summary>显示或隐藏多输出节点的指定端口；布局状态不得删除或改变语义连接。</summary>
    /// <param name="nodeId">节点标识。</param>
    /// <param name="portKey">端口键。</param>
    /// <param name="visible">是否显示端口。</param>
    public bool SetOutputPortVisible(string nodeId, string portKey, bool visible)
    {
        var node = GetCanvasNodeOrThrow(nodeId);
        var outputs = GetDeclaredPorts(nodeId, WorkflowPortDirection.Output);
        var port = outputs.FirstOrDefault(item => item.Key == portKey);
        if (outputs.Count <= 1 || port is null) return false;
        if (node.IsOutputPortHidden(port) != visible) return false;
        var before = node.HiddenOutputPorts.ToArray();
        var layout = new NodeLayoutState(node.X, node.Y, node.Width, node.Height);
        var ports = CapturePortPoints(nodeId);
        node.SetOutputPortHidden(port, !visible);
        var after = node.HiddenOutputPorts.ToArray();
        EnsureNodeDisplaySize(node);
        var waypoints = RealignWaypoints(ports);
        node.HiddenOutputPorts.Clear();
        foreach (var key in before) node.HiddenOutputPorts.Add(key);
        (node.X, node.Y, node.Width, node.Height) = (layout.X, layout.Y, layout.Width, layout.Height);
        void Apply(string[] keys, bool forward)
        {
            node.HiddenOutputPorts.Clear();
            foreach (var key in keys) node.HiddenOutputPorts.Add(key);
            EnsureNodeDisplaySize(node);
            foreach (var change in waypoints) SetWaypoints(change.Connection, forward ? change.After : change.Before);
        }
        Execute(new DesignerOperation(() => Apply(after, true), () => Apply(before, false)));
        return true;
    }

    /// <summary>节点上有拐点的连线两端端口当前的位置（保存坐标），改端口前记下，改完后用来挪拐点。</summary>
    private Dictionary<WorkflowConnectionModel, (WorkflowPoint? From, WorkflowPoint? To)> CapturePortPoints(string nodeId) =>
        Document.Connections
            .Where(connection => connection.Waypoints.Count > 0 && (connection.FromNodeId == nodeId || connection.ToNodeId == nodeId))
            .ToDictionary(connection => connection, connection => (PortPoint(connection, true), PortPoint(connection, false)));

    private WorkflowPoint? PortPoint(WorkflowConnectionModel connection, bool from)
    {
        var screen = from
            ? WorkflowDesignerInteraction.FindPortPoint(this, connection.FromNodeId, connection.FromPort, WorkflowPortDirection.Output, connection.FromSide)
            : WorkflowDesignerInteraction.FindPortPoint(this, connection.ToNodeId, connection.ToPort, WorkflowPortDirection.Input, connection.ToSide);
        return screen is { } point ? ToStoredPoint(WorkflowDesignerGeometry.ScreenToCanvas(this, point.X, point.Y)) : null;
    }

    /// <summary>
    /// 加 / 减端口、改尺寸后端口会挪位置（例如下边从一个端口变成两个）。原来紧挨端口、和端口在一条线上的拐点
    /// （连同同一条线上的后续拐点）跟着挪到新的端口线上，不然最后一段会多出一个折。只算出新拐点，不改文档。
    /// </summary>
    private IReadOnlyList<WaypointChange> RealignWaypoints(Dictionary<WorkflowConnectionModel, (WorkflowPoint? From, WorkflowPoint? To)> before)
    {
        var changes = new List<WaypointChange>();
        foreach (var pair in before)
        {
            var connection = pair.Key;
            var points = connection.Waypoints.ToArray();
            var changed = false;
            if (pair.Value.From is { } oldFrom && PortPoint(connection, true) is { } newFrom)
                changed |= ShiftRun(points, 0, 1, oldFrom, newFrom,
                    connection.FromSide ?? WorkflowDesignerInteraction.FindPortSide(this, connection.FromNodeId, connection.FromPort, WorkflowPortDirection.Output));
            if (pair.Value.To is { } oldTo && PortPoint(connection, false) is { } newTo)
                changed |= ShiftRun(points, points.Length - 1, -1, oldTo, newTo,
                    connection.ToSide ?? WorkflowDesignerInteraction.FindPortSide(this, connection.ToNodeId, connection.ToPort, WorkflowPortDirection.Input));
            if (changed) changes.Add(new WaypointChange(connection, connection.Waypoints.ToArray(), points));
        }
        return changes;
    }

    private static bool ShiftRun(WorkflowPoint[] points, int index, int step, WorkflowPoint oldPort, WorkflowPoint newPort, WorkflowPortSide side)
    {
        if (index < 0 || index >= points.Length) return false;
        var horizontal = side is WorkflowPortSide.Left or WorkflowPortSide.Right;
        var oldLine = horizontal ? oldPort.Y : oldPort.X;
        var newLine = horizontal ? newPort.Y : newPort.X;
        var first = horizontal ? points[index].Y : points[index].X;
        if (Math.Abs(newLine - oldLine) < 0.01 || Math.Abs(first - oldLine) > WorkflowDesignerGeometry.GridSize / 2 + 0.01) return false;
        for (var i = index; i >= 0 && i < points.Length; i += step)
        {
            if (Math.Abs((horizontal ? points[i].Y : points[i].X) - first) > 0.01) break;
            points[i] = horizontal ? new WorkflowPoint(points[i].X, newLine) : new WorkflowPoint(newLine, points[i].Y);
        }
        return true;
    }

    private sealed record WaypointChange(WorkflowConnectionModel Connection, WorkflowPoint[] Before, WorkflowPoint[] After);

    /// <summary>执行设计器操作、维护撤销栈并发出变更通知。</summary>
    /// <param name="operation">要执行并登记的设计器操作。</param>
    private void Execute(DesignerOperation operation)
    {
        // 展开区里的编辑记到最外层画布的撤销栈；撤销时也通知展开区自己刷新。
        if (_owner is not null)
        {
            UndoOwner.Execute(new DesignerOperation(
                () => { operation.Do(); RaiseChanged(WorkflowDesignerChangeKind.Document); },
                () => { operation.Undo(); RaiseChanged(WorkflowDesignerChangeKind.Document); }));
            return;
        }
        operation.Do();
        _undo.Push(operation);
        _redo.Clear();
        RaiseChanged(WorkflowDesignerChangeKind.Document);
    }

    private ConfigurationState CaptureConfigurationState(WorkflowCanvasNode node) => new(
        WorkflowNodeConfigurationSnapshotter.Capture(node.Node),
        new NodeLayoutState(node.X, node.Y, node.Width, node.Height),
        node.HiddenOutputPorts.OrderBy(key => key, StringComparer.Ordinal).ToArray(),
        Document.Connections.ToDictionary(
            connection => connection,
            connection => new ConnectionContractState(connection.State, connection.Diagnostic)));

    private static void ApplyConfigurationState(WorkflowCanvasNode node, ConfigurationState state)
    {
        WorkflowNodeConfigurationSnapshotter.Restore(node.Node, state.NodeSnapshot);
        node.X = state.Layout.X;
        node.Y = state.Layout.Y;
        node.Width = state.Layout.Width;
        node.Height = state.Layout.Height;
        node.HiddenOutputPorts.Clear();
        foreach (var portKey in state.HiddenOutputPorts)
            node.HiddenOutputPorts.Add(portKey);
        foreach (var pair in state.ConnectionStates)
        {
            pair.Key.State = pair.Value.State;
            pair.Key.Diagnostic = pair.Value.Diagnostic;
        }
    }

    private void RefreshConnectionStates()
    {
        var nodeMap = Document.Nodes
            .GroupBy(item => item.Node.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var connection in Document.Connections)
        {
            string? diagnostic = null;
            if (!nodeMap.TryGetValue(connection.FromNodeId, out var source))
                diagnostic = $"连接来源节点不存在：{connection.FromNodeId}。";
            else if (!GetDeclaredPorts(source.Node.Id, WorkflowPortDirection.Output)
                         .Any(port => string.Equals(port.Key, connection.FromPort, StringComparison.Ordinal)))
                diagnostic = $"节点 {connection.FromNodeId} 不再声明输出端口 {connection.FromPort}。";
            else if (!nodeMap.TryGetValue(connection.ToNodeId, out var target))
                diagnostic = $"连接目标节点不存在：{connection.ToNodeId}。";
            else if (!GetDeclaredPorts(target.Node.Id, WorkflowPortDirection.Input)
                         .Any(port => string.Equals(port.Key, connection.ToPort, StringComparison.Ordinal)))
                diagnostic = $"节点 {connection.ToNodeId} 不再声明输入端口 {connection.ToPort}。";

            connection.State = diagnostic is null
                ? WorkflowConnectionState.Active
                : WorkflowConnectionState.Detached;
            connection.Diagnostic = diagnostic;
        }
    }

    private void RestoreLayout(
        IReadOnlyDictionary<string, NodeLayoutState> nodes,
        IReadOnlyDictionary<WorkflowConnectionModel, WorkflowPoint[]> routes)
    {
        foreach (var node in Document.Nodes)
        {
            if (!nodes.TryGetValue(node.Node.Id, out var state))
                continue;
            node.X = state.X;
            node.Y = state.Y;
            node.Width = state.Width;
            node.Height = state.Height;
        }
        foreach (var pair in routes)
            SetWaypoints(pair.Key, pair.Value);
    }

    /// <summary>查找指定画布节点；不存在时抛出异常。</summary>
    /// <param name="nodeId">节点标识。</param>
    private WorkflowCanvasNode GetCanvasNodeOrThrow(string nodeId) =>
        Document.Nodes.FirstOrDefault(item => item.Node.Id == nodeId)
        ?? throw new KeyNotFoundException($"画布中不存在节点 {nodeId}。");

    /// <summary>清理连接拐点，移除重复点和不必要的共线点。</summary>
    /// <param name="points">路径点或候选点集合。</param>
    /// <param name="tolerance">比较或命中测试允许的误差。</param>
    private static WorkflowPoint[] NormalizeWaypoints(
        IEnumerable<WorkflowPoint> points,
        double tolerance = 6)
    {
        var normalized = new List<WorkflowPoint>();
        foreach (var source in points)
        {
            var point = source;
            var nearbyIndex = normalized.FindIndex(item => Distance(item, point) <= tolerance);
            if (nearbyIndex >= 0)
                point = normalized[nearbyIndex];
            if (normalized.Count > 0)
            {
                var previous = normalized[^1];
                if (Distance(previous, point) <= tolerance)
                    continue;
                if (Math.Abs(previous.X - point.X) <= tolerance)
                    point = new WorkflowPoint(previous.X, point.Y);
                if (Math.Abs(previous.Y - point.Y) <= tolerance)
                    point = new WorkflowPoint(point.X, previous.Y);
            }
            normalized.Add(point);
        }

        for (var index = normalized.Count - 2; index > 0; index--)
        {
            var previous = normalized[index - 1];
            var current = normalized[index];
            var next = normalized[index + 1];
            if ((Math.Abs(previous.X - current.X) <= tolerance && Math.Abs(current.X - next.X) <= tolerance)
                || (Math.Abs(previous.Y - current.Y) <= tolerance && Math.Abs(current.Y - next.Y) <= tolerance))
            {
                normalized.RemoveAt(index);
            }
        }
        return normalized.ToArray();
    }

    /// <summary>判断两个值或坐标是否在允许误差内相等。</summary>
    /// <param name="first">第一个值或坐标。</param>
    /// <param name="second">第二个值或坐标。</param>
    /// <param name="tolerance">比较或命中测试允许的误差。</param>
    private static bool NearlyEqual(WorkflowPoint first, WorkflowPoint second, double tolerance = 0.001) =>
        Math.Abs(first.X - second.X) <= tolerance && Math.Abs(first.Y - second.Y) <= tolerance;

    /// <summary>计算两个点之间的欧氏距离。</summary>
    /// <param name="first">第一个值或坐标。</param>
    /// <param name="second">第二个值或坐标。</param>
    private static double Distance(WorkflowPoint first, WorkflowPoint second) =>
        Math.Sqrt(Math.Pow(first.X - second.X, 2) + Math.Pow(first.Y - second.Y, 2));

    /// <summary>用给定坐标集合重建连接的拐点列表。</summary>
    /// <param name="connection">目标连接。</param>
    /// <param name="points">路径点或候选点集合。</param>
    private static void SetWaypoints(
        WorkflowConnectionModel connection,
        IEnumerable<WorkflowPoint> points)
    {
        connection.Waypoints.Clear();
        foreach (var point in points)
            connection.Waypoints.Add(point);
    }

    /// <summary>验证连接引用的节点、端口和方向是否合法。</summary>
    /// <param name="connection">目标连接。</param>
    private void ValidateConnection(WorkflowConnectionModel connection)
    {
        Guard.NotNull(connection);
        if (!Document.Connections.Contains(connection))
            throw new InvalidOperationException("连接不属于当前画布。");
    }

    /// <summary>查找节点端口；端口不存在时抛出异常。</summary>
    /// <param name="node">目标画布节点或节点模型。</param>
    /// <param name="portKey">端口键。</param>
    /// <param name="direction">端口方向或路径方向。</param>
    private WorkflowPortDescriptor GetPortOrThrow(
        IWorkflowNodeModel node,
        string portKey,
        WorkflowPortDirection direction)
    {
        var descriptor = Catalog.GetOrThrow(node.NodeType);
        return descriptor.GetPorts(node).FirstOrDefault(port => port.Direction == direction && port.Key == portKey)
            ?? throw new InvalidOperationException($"节点 {node.Id} 未声明{direction}端口 {portKey}。");
    }

    /// <summary>根据标题和端口数量扩展节点的最小显示尺寸。</summary>
    /// <param name="node">目标画布节点或节点模型。</param>
    private void EnsureNodeDisplaySize(WorkflowCanvasNode node)
    {
        static double TextWidth(string text) => Math.Max(12, text.Sum(character => character > 255 ? 13d : 7.5d));
        var ports = Catalog.GetOrThrow(node.Node.NodeType).GetPorts(node.Node)
            .Where(port => port.Direction != WorkflowPortDirection.Output || IsOutputPortShown(node, port))
            .ToArray();
        var groups = ports.GroupBy(node.GetPortSide).ToDictionary(group => group.Key, group => group.ToArray());
        var titleWidth = TextWidth(node.Node.Title);
        var horizontalPortWidth = groups
            .Where(group => group.Key is WorkflowPortSide.Top or WorkflowPortSide.Bottom)
            .Select(group => group.Value.Sum(port => TextWidth(WorkflowPorts.GetDisplayName(port.Key)) + 24))
            .DefaultIfEmpty(0)
            .Max();
        var sideLabelWidth = groups
            .Where(group => group.Key is WorkflowPortSide.Left or WorkflowPortSide.Right)
            .SelectMany(group => group.Value)
            .Select(port => TextWidth(WorkflowPorts.GetDisplayName(port.Key)))
            .DefaultIfEmpty(0)
            .Max();
        // 标题行单行：左侧状态点和图标、标题、右侧为序号/判定/耗时固定预留的区域。
        var headerWidth = WorkflowDesignerGeometry.HeaderLeadingWidth + titleWidth + WorkflowDesignerGeometry.HeaderRuntimeGap
            + WorkflowDesignerGeometry.HeaderRuntimeReserve + WorkflowDesignerGeometry.HeaderTrailingWidth;
        var requiredWidth = Math.Max(Math.Max(WorkflowDesignerGeometry.DefaultNodeWidth, sideLabelWidth + 24),
            Math.Max(headerWidth, Math.Max(horizontalPortWidth + 20, titleWidth + sideLabelWidth * 2 + 72)));
        var rows = WorkflowDesignerGeometry.GetNodeRows(ports.Select(port => (port, node.GetPortSide(port))));
        var requiredHeight = rows.NodeHeight;
        // 尺寸始终取整格（与是否吸附无关），切换吸附不会改变节点大小。
        requiredWidth = WorkflowDesignerGeometry.QuantizeNodeWidth(requiredWidth);
        requiredHeight = WorkflowDesignerGeometry.QuantizeNodeHeight(requiredHeight);
        if (Math.Abs(node.Width - requiredWidth) < 0.01 && Math.Abs(node.Height - requiredHeight) < 0.01)
            return;
        // 已有尺寸时保持中心不动；未设定尺寸（0）时保持左上角不动。
        var centerX = node.X + (node.Width > 0 ? node.Width / 2 : requiredWidth / 2);
        var centerY = node.Y + (node.Height > 0 ? node.Height / 2 : requiredHeight / 2);
        node.Width = requiredWidth;
        node.Height = requiredHeight;
        var position = SnapNodePosition(node, new WorkflowPoint(centerX - node.Width / 2, centerY - node.Height / 2));
        node.X = position.X;
        node.Y = position.Y;
    }

    /// <summary>根据节点类型生成画布内不重复的节点标识。</summary>
    /// <param name="nodeType">节点类型键。</param>
    private string CreateUniqueNodeId(string nodeType) =>
        CreateUniqueNodeId(nodeType, new HashSet<string>(Document.Nodes.Select(item => item.Node.Id), StringComparer.Ordinal));

    /// <summary>根据节点类型生成画布内不重复的节点标识。</summary>
    /// <param name="nodeType">节点类型键。</param>
    /// <param name="reserved">已经占用、不可重复使用的标识集合。</param>
    private static string CreateUniqueNodeId(string nodeType, ISet<string> reserved)
    {
        var prefix = new string(nodeType.Where(char.IsLetterOrDigit).ToArray());
        if (prefix.Length == 0)
            prefix = "Node";
        var index = 1;
        string candidate;
        do candidate = $"{prefix}{index++}";
        while (reserved.Contains(candidate));
        return candidate;
    }

    /// <summary>发布指定类型的设计器变更事件。</summary>
    /// <param name="kind">节点、页面或变更类型。</param>
    private void RaiseChanged(WorkflowDesignerChangeKind kind)
    {
        if (kind == WorkflowDesignerChangeKind.Document)
            InvalidateExpansion();
        Changed?.Invoke(this, new WorkflowDesignerChangedEventArgs(kind));
        // 展开区的文档变化也是上层文档的变化（标记修改、重画、重算展开大小）。
        if (kind == WorkflowDesignerChangeKind.Document) _owner?.RaiseChanged(kind);
    }

    private sealed record ConfigurationState(
        IWorkflowNodeModel NodeSnapshot,
        NodeLayoutState Layout,
        IReadOnlyList<string> HiddenOutputPorts,
        IReadOnlyDictionary<WorkflowConnectionModel, ConnectionContractState> ConnectionStates);

    private readonly record struct NodeLayoutState(double X, double Y, double Width, double Height);

    private readonly record struct ConnectionContractState(WorkflowConnectionState State, string? Diagnostic);

    /// <summary>封装一对执行与撤销委托。</summary>
    /// <param name="Do">执行委托。</param>
    /// <param name="Undo">撤销委托。</param>
    private sealed record DesignerOperation(Action Do, Action Undo);
}
