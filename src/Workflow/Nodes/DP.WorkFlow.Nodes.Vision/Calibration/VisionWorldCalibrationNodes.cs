using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>标定点的来源。</summary>
public enum EVisionCalibrationPointSource
{
    /// <summary>在表格里填写图像点与世界点。</summary>
    [Description("表格")]
    Table = 0,
    /// <summary>读取“标定点采集”节点写的点文件（九点标定等自动采点）。</summary>
    [Description("点文件")]
    File = 1,
    /// <summary>在输入图像中找标定板，世界坐标就是板面坐标（毫米）。</summary>
    [Description("标定板")]
    Board = 2
}

/// <summary>一组图像点 ↔ 世界点。</summary>
public sealed class WorkflowWorldCalibrationPoint
{
    /// <summary>图像 X（原图像素边界坐标）。</summary>
    [DisplayName("图像X")] public double ImageX { get; set; }
    /// <summary>图像 Y。</summary>
    [DisplayName("图像Y")] public double ImageY { get; set; }
    /// <summary>世界 X。</summary>
    [DisplayName("世界X")] public double WorldX { get; set; }
    /// <summary>世界 Y。</summary>
    [DisplayName("世界Y")] public double WorldY { get; set; }
}

/// <summary>一个图像点（旋转轨迹）。</summary>
public sealed class WorkflowImageTrackPoint
{
    /// <summary>图像 X。</summary>
    [DisplayName("图像X")] public double ImageX { get; set; }
    /// <summary>图像 Y。</summary>
    [DisplayName("图像Y")] public double ImageY { get; set; }
}

/// <summary>
/// 标定（像素→世界）：把一台相机的原图像素标到一个平面坐标（世界/机械坐标）。
/// 模型可选相似/仿射/透视；可带镜头参数在点上去畸变（不用每帧重采样整图）；可由旋转轨迹点求旋转中心供对位使用。
/// 点来自表格、“标定点采集”写的点文件，或输入图像中的标定板。平面映射由所选引擎（OpenCV/HALCON/托管）求解。
/// </summary>
[WorkflowNode("Vision.Calibrate", DisplayName = "标定（像素→世界）", Category = WorkflowVisionCategories.Calibration, OutputType = typeof(VisionCalibration), Icon = "calibration")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class CalibrateVisionWorldNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.Calibrate";

    /// <summary>平面映射求解实现。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.calibration-points" };
    /// <summary>标定板检测实现。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection DetectorAlgorithm { get; set; } = new() { ImplementationId = "opencv.calibration-target" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => PointSource == EVisionCalibrationPointSource.Board
        ? new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IPointCalibrator), Algorithm), new WorkflowVisionAlgorithmSlot("detector", typeof(ICalibrationTargetDetector), DetectorAlgorithm) }
        : new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IPointCalibrator), Algorithm) };

    /// <summary>点来源。</summary>
    [WorkflowProperty("点来源", "表格：手填；点文件：读“标定点采集”写的文件（九点标定）；标定板：在输入图像里找标定板，世界坐标为板面毫米坐标。", Category = "标定点")]
    public EVisionCalibrationPointSource PointSource { get; set; }

    /// <summary>映射模型。</summary>
    [WorkflowProperty("映射模型", "相似：等比缩放+旋转，允许镜像（图像 Y 向下、机械 Y 向上时需要），≥2 点；仿射：两轴独立缩放，≥3 点；透视：相机与平面不平行时用，≥4 点。", Category = "标定")]
    public ECalibrationModel Model { get; set; } = ECalibrationModel.Affine;

    /// <summary>标定点表。</summary>
    [WorkflowProperty("标定点", "每行一组：图像点（原图像素）和它在世界坐标中的位置。", Category = "标定点")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Table))]
    public List<WorkflowWorldCalibrationPoint> Points { get; set; } = new();

    /// <summary>旋转轨迹点表。</summary>
    [WorkflowProperty("旋转轨迹点", "可选：平台转几个角度时同一个 Mark 在图像中的位置（≥3 个），用来求旋转中心（对位需要）。", Category = "标定点")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Table))]
    public List<WorkflowImageTrackPoint> RotationPoints { get; set; } = new();

    /// <summary>点文件。</summary>
    [WorkflowProperty("点文件", "“标定点采集”节点写的文件；文件更新后自动重新标定。", Category = "标定点")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.File))]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath)]
    public string PointFile { get; set; } = string.Empty;

    /// <summary>标定板图像。</summary>
    [WorkflowProperty("输入图像", "拍到标定板的图像；板放在要测量的平面上。", Category = "标定板")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Board))]
    public WorkflowInput<ImageFrame> Frame { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>标定板类型。</summary>
    [WorkflowProperty("标定板", "棋盘格（行列数指内角点数）或对称圆点阵（浅底深圆，行列数指圆点数）。", Category = "标定板")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Board))]
    public ECalibrationTarget Target { get; set; }
    /// <summary>列数。</summary>
    [WorkflowProperty("列数", "每行点数，3..64。", Category = "标定板")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Board))]
    public int Columns { get; set; } = 9;
    /// <summary>行数。</summary>
    [WorkflowProperty("行数", "3..64。", Category = "标定板")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Board))]
    public int Rows { get; set; } = 6;
    /// <summary>点间距。</summary>
    [WorkflowProperty("点间距", "相邻点间距（毫米）。世界原点在 0 号点（左上），X 沿行、Y 沿列。", Category = "标定板")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Board))]
    public double Pitch { get; set; } = 10;

    /// <summary>世界坐标名称。</summary>
    [WorkflowProperty("世界坐标名称", "例如“机械坐标”；多台相机标到同一名称即共用一个世界坐标。", Category = "标定")]
    public string WorldName { get; set; } = "机械坐标";
    /// <summary>单位。</summary>
    [WorkflowProperty("单位", "世界坐标的单位；作为本帧坐标系使用时必须是 mm。", Category = "标定")]
    public string Unit { get; set; } = "mm";
    /// <summary>相机标识。</summary>
    [WorkflowProperty("相机标识", "这份标定属于哪台相机（逻辑源名）；映射时拒绝别的相机的图。留空：标定板方式取输入图像的相机，其他方式不检查。", Category = "标定")]
    public string CameraId { get; set; } = string.Empty;
    /// <summary>标定图像宽。</summary>
    [WorkflowProperty("图像宽", "标定适用的图像尺寸，映射时尺寸不符会报错；标定板方式取输入图像尺寸。", Category = "标定")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Table), nameof(EVisionCalibrationPointSource.File))]
    public int ImageWidth { get; set; }
    /// <summary>标定图像高。</summary>
    [WorkflowProperty("图像高", "标定适用的图像高度。", Category = "标定")]
    [WorkflowPropertyVisibleWhen(nameof(PointSource), nameof(EVisionCalibrationPointSource.Table), nameof(EVisionCalibrationPointSource.File))]
    public int ImageHeight { get; set; }
    /// <summary>镜头参数。</summary>
    [WorkflowProperty("镜头参数", "可选，11 个数：宽 高 fx fy cx cy k1 k2 p1 p2 k3（与“图像去畸变”相同）。填写后在点上去畸变，检测仍用原图；留空表示不考虑畸变。", Category = "标定")]
    public string LensParameters { get; set; } = string.Empty;
    /// <summary>误差上限。</summary>
    [WorkflowProperty("误差上限", "拟合残差均方根（世界单位）超过它即标定失败；0 表示不检查。", Category = "标定")]
    public double MaximumRms { get; set; }

    internal CameraIntrinsics? Lens() => string.IsNullOrWhiteSpace(LensParameters) ? null : CameraIntrinsicsText.Parse(LensParameters);

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(typeof(EVisionCalibrationPointSource), PointSource) || !Enum.IsDefined(typeof(ECalibrationModel), Model)) errors.Add("点来源或映射模型无效。");
        if (string.IsNullOrWhiteSpace(WorldName) || string.IsNullOrWhiteSpace(Unit)) errors.Add("世界坐标名称和单位不能为空。");
        if (!Polyfill.IsFinite(MaximumRms) || MaximumRms < 0) errors.Add("误差上限必须≥0。");
        CameraIntrinsics? lens = null;
        try { lens = Lens(); }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { errors.Add("镜头参数无效：" + ex.Message); }
        switch (PointSource)
        {
            case EVisionCalibrationPointSource.Table:
                if (ImageWidth < 1 || ImageHeight < 1) errors.Add("请填写标定图像尺寸。");
                if (Points is null || RotationPoints is null || Points.Any(p => p is null) || RotationPoints.Any(p => p is null)) { errors.Add("标定点表无效。"); break; }
                if (RotationPoints.Count is > 0 and < 3) errors.Add("旋转轨迹点至少 3 个。");
                if (errors.Count == 0)
                {
                    try { PlaneCalibration.Validate(TableSamples(), Model); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { errors.Add(ex.Message); }
                }
                break;
            case EVisionCalibrationPointSource.File:
                if (ImageWidth < 1 || ImageHeight < 1) errors.Add("请填写标定图像尺寸。");
                if (string.IsNullOrWhiteSpace(PointFile)) errors.Add("点文件不能为空。");
                break;
            case EVisionCalibrationPointSource.Board:
                if (Frame is null || Frame.Source != WorkflowValueSource.Binding || Frame.Binding is null || Frame.LiteralValue is not null) errors.Add("标定板方式需要绑定输入图像。");
                if (Columns < 3 || Columns > 64 || Rows < 3 || Rows > 64) errors.Add("行列数必须为3..64。");
                if (!Polyfill.IsFinite(Pitch) || Pitch <= 0) errors.Add("点间距必须为正。");
                if (!Enum.IsDefined(typeof(ECalibrationTarget), Target)) errors.Add("标定板类型无效。");
                break;
        }
        if (lens is not null && PointSource != EVisionCalibrationPointSource.Board && (lens.Width != ImageWidth || lens.Height != ImageHeight))
            errors.Add("镜头参数的图像尺寸与标定图像尺寸不同。");
        return errors;
    }

    // 原图像素点；去畸变由 VisionCalibration.Solve 统一做（点数/共线检查与是否去畸变无关）。
    private CalibrationSample[] TableSamples() => Points.Select(p =>
        new CalibrationSample(new Coordinate2D(p.ImageX, p.ImageY), new Coordinate2D(p.WorldX, p.WorldY))).ToArray();

    internal (CalibrationSample[] Samples, Coordinate2D[] Rotation) ReadTable() => (TableSamples(),
        RotationPoints.Select(p => new Coordinate2D(p.ImageX, p.ImageY)).ToArray());
}

/// <summary>执行标定。点文件按（路径、修改时间、大小）缓存解析结果。</summary>
public sealed class CalibrateVisionWorldNodeHandler : WorkflowSideEffectFreeNodeHandler<CalibrateVisionWorldNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(CalibrateVisionWorldNodeModel node) =>
        node.PointSource == EVisionCalibrationPointSource.Board
            ? new[] { WorkflowRuntimeCapabilityRequirement.Require<IPointCalibrator>(), WorkflowRuntimeCapabilityRequirement.Require<ICalibrationTargetDetector>() }
            : new[] { WorkflowRuntimeCapabilityRequirement.Require<IPointCalibrator>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(CalibrateVisionWorldNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lens = node.Lens();
        CalibrationSample[] samples;
        Coordinate2D[] rotation;
        int width = node.ImageWidth, height = node.ImageHeight;
        var camera = (node.CameraId ?? string.Empty).Trim();
        switch (node.PointSource)
        {
            case EVisionCalibrationPointSource.Table:
                (samples, rotation) = node.ReadTable();
                break;
            case EVisionCalibrationPointSource.File:
                var file = WorkflowCalibrationPointFile.Read(node.PointFile);
                (samples, rotation) = (file.Samples.ToArray(), file.Rotation.ToArray());
                break;
            default:
                var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入图像为空。");
                var spec = new CalibrationTargetSpec(node.Target, node.Columns, node.Rows, node.Pitch);
                using (var gray = frame.Image.Info.Layout == EPixelLayout.Gray8 ? frame.Image.Retain() : VisionImage.ToGray8(frame.Image, cancellationToken))
                {
                    var observed = WorkflowVisionAlgorithmInvocation.Invoke(context, "detector", node.DetectorAlgorithm, "opencv.calibration-target",
                        (ICalibrationTargetDetector detector) => detector.Detect(gray, spec, cancellationToken), cancellationToken)
                        ?? throw new InvalidOperationException("图像中没有找到完整的标定板。");
                    samples = observed.ImagePoints.Select((p, i) => new CalibrationSample(new Coordinate2D(p.X, p.Y),
                        new Coordinate2D(spec.ObjectPoint(i).X, spec.ObjectPoint(i).Y))).ToArray();
                }
                rotation = Array.Empty<Coordinate2D>();
                width = frame.Image.Info.Width; height = frame.Image.Info.Height;
                if (camera.Length == 0) camera = frame.SourceId;
                break;
        }
        var calibration = WorkflowVisionAlgorithmInvocation.Invoke(context, "algorithm", node.Algorithm, "opencv.calibration-points",
            (IPointCalibrator calibrator) => VisionCalibration.Solve(calibrator, samples, node.Model, node.WorldName, node.Unit, camera, width, height, lens,
                rotation.Length == 0 ? null : rotation, cancellationToken), cancellationToken);
        if (node.MaximumRms > 0 && calibration.RmsError > node.MaximumRms)
            throw new InvalidOperationException(FormattableString.Invariant($"标定残差 RMS {calibration.RmsError:G4}{calibration.Unit} 超过上限 {node.MaximumRms:G4}。"));
        context.Trace("Calibrate", calibration.Summary, new Dictionary<string, object?> { ["Rms"] = calibration.RmsError, ["Points"] = samples.Length });
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: calibration));
    }
}

/// <summary>
/// 标定点文件：文本，每行一条，“P,图像X,图像Y,世界X,世界Y”为标定点，“R,图像X,图像Y”为旋转轨迹点，# 开头为注释。
/// 数值用 InvariantCulture。由“标定点采集”追加，由“标定”读取。
/// </summary>
public static class WorkflowCalibrationPointFile
{
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime Time, long Length, Content Content)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>文件内容。</summary>
    /// <param name="Samples">标定点。</param><param name="Rotation">旋转轨迹点。</param>
    public sealed record Content(IReadOnlyList<CalibrationSample> Samples, IReadOnlyList<Coordinate2D> Rotation);

    /// <summary>相对路径按程序目录解析（与“写CSV”等节点一致）。</summary>
    public static string Resolve(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path));

    /// <summary>读取（按修改时间和大小缓存）。</summary>
    public static Content Read(string path)
    {
        var full = Resolve(path);
        var info = new FileInfo(full);
        if (!info.Exists) throw new FileNotFoundException("标定点文件不存在。", full);
        if (Cache.TryGetValue(full, out var cached) && cached.Time == info.LastWriteTimeUtc && cached.Length == info.Length)
            return cached.Content;
        string[] lines;
        lock (Locks.GetOrAdd(full, _ => new object())) lines = File.ReadAllLines(full, Encoding.UTF8);
        var samples = new List<CalibrationSample>();
        var rotation = new List<Coordinate2D>();
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var parts = line.Split(',');
            double Number(int index) => index < parts.Length && double.TryParse(parts[index].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && Polyfill.IsFinite(v)
                ? v : throw new FormatException($"标定点文件第 {i + 1} 行格式错误：{line}");
            switch (parts[0].Trim().ToUpperInvariant())
            {
                case "P": samples.Add(new CalibrationSample(new Coordinate2D(Number(1), Number(2)), new Coordinate2D(Number(3), Number(4)))); break;
                case "R": rotation.Add(new Coordinate2D(Number(1), Number(2))); break;
                default: throw new FormatException($"标定点文件第 {i + 1} 行类型应为 P 或 R：{line}");
            }
        }
        var content = new Content(samples, rotation);
        Cache[full] = (info.LastWriteTimeUtc, info.Length, content);
        return content;
    }

    /// <summary>追加一行；<paramref name="startNew"/> 为真时先清空文件。返回追加后的标定点数与旋转点数。</summary>
    public static (int Points, int Rotation) Append(string path, bool startNew, string line)
    {
        var full = Resolve(path);
        lock (Locks.GetOrAdd(full, _ => new object()))
        {
            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (startNew || !File.Exists(full))
                File.WriteAllText(full, "# 标定点文件：P,图像X,图像Y,世界X,世界Y / R,图像X,图像Y\r\n", new UTF8Encoding(false));
            File.AppendAllText(full, line + "\r\n", new UTF8Encoding(false));
            Cache.TryRemove(full, out _);
        }
        var content = Read(full);
        return (content.Samples.Count, content.Rotation.Count);
    }
}

/// <summary>采集的点类型。</summary>
public enum EVisionCalibrationPointKind
{
    /// <summary>标定点：图像点 + 世界点。</summary>
    [Description("标定点")]
    Point = 0,
    /// <summary>旋转轨迹点：只记图像点。</summary>
    [Description("旋转轨迹点")]
    Rotation = 1
}

/// <summary>标定点采集的输出。</summary>
public sealed record WorkflowCalibrationCollectResult(
    [property: DisplayName("点文件")] string FilePath,
    [property: DisplayName("标定点数")] int PointCount,
    [property: DisplayName("旋转点数")] int RotationCount);

/// <summary>
/// 标定点采集：每执行一次往点文件追加一组“图像点 ↔ 世界点”（或一个旋转轨迹点），配合循环、运动和定位节点做九点标定，
/// 采完后用“标定”节点的“点文件”方式求解。相机随轴运动时，世界点通常填负的轴位置（或按机构关系换算）。
/// </summary>
[WorkflowNode("Vision.CollectCalibrationPoint", DisplayName = "标定点采集", Category = WorkflowVisionCategories.Calibration, OutputType = typeof(WorkflowCalibrationCollectResult), Icon = "calibration")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class CollectVisionCalibrationPointNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator
{
    /// <inheritdoc/>
    public override string NodeType => "Vision.CollectCalibrationPoint";
    /// <summary>点文件。</summary>
    [WorkflowProperty("点文件", "追加写入的文件；“标定”节点用“点文件”方式读取它。", Category = "采集")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath)]
    public string PointFile { get; set; } = "Calibration/points.csv";
    /// <summary>点类型。</summary>
    [WorkflowProperty("点类型", "标定点：图像点和世界点一组；旋转轨迹点：平台转不同角度时 Mark 的图像点（≥3 个，用于求旋转中心）。", Category = "采集")]
    public EVisionCalibrationPointKind Kind { get; set; }
    /// <summary>重新开始。</summary>
    [WorkflowProperty("清空后写入", "为真时先清空文件再写这一点（例如绑定“循环序号=0”），开始新一轮标定。", Category = "采集")]
    public WorkflowInput<bool> StartNew { get; set; } = WorkflowInput<bool>.FromLiteral(false);
    /// <summary>图像 X。</summary>
    [WorkflowProperty("图像X", "Mark 在原图中的位置，绑定定位或测量结果。", Category = "图像点")]
    public WorkflowInput<double> ImageX { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>图像 Y。</summary>
    [WorkflowProperty("图像Y", "Mark 在原图中的位置。", Category = "图像点")]
    public WorkflowInput<double> ImageY { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>世界 X。</summary>
    [WorkflowProperty("世界X", "此时 Mark 的世界坐标，通常绑定轴位置。", Category = "世界点")]
    [WorkflowPropertyVisibleWhen(nameof(Kind), nameof(EVisionCalibrationPointKind.Point))]
    public WorkflowInput<double> WorldX { get; set; } = WorkflowInput<double>.FromLiteral(0);
    /// <summary>世界 Y。</summary>
    [WorkflowProperty("世界Y", "此时 Mark 的世界坐标。", Category = "世界点")]
    [WorkflowPropertyVisibleWhen(nameof(Kind), nameof(EVisionCalibrationPointKind.Point))]
    public WorkflowInput<double> WorldY { get; set; } = WorkflowInput<double>.FromLiteral(0);

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(PointFile)) errors.Add("点文件不能为空。");
        if (!Enum.IsDefined(typeof(EVisionCalibrationPointKind), Kind)) errors.Add("点类型无效。");
        if (new[] { ImageX, ImageY, WorldX, WorldY }.Any(i => i is null || i.Validate() is not null) || StartNew is null || StartNew.Validate() is not null)
            errors.Add("坐标输入无效。");
        return errors;
    }
}

/// <summary>执行标定点采集（写文件，有副作用：再执行一次会多一行）。</summary>
public sealed class CollectVisionCalibrationPointNodeHandler : WorkflowNodeHandler<CollectVisionCalibrationPointNodeModel>
{
    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(CollectVisionCalibrationPointNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string N(double v) => Polyfill.IsFinite(v) ? v.ToString("R", CultureInfo.InvariantCulture) : throw new InvalidOperationException("坐标必须是有限数。");
        var line = node.Kind == EVisionCalibrationPointKind.Point
            ? $"P,{N(context.ResolveInput(node.ImageX))},{N(context.ResolveInput(node.ImageY))},{N(context.ResolveInput(node.WorldX))},{N(context.ResolveInput(node.WorldY))}"
            : $"R,{N(context.ResolveInput(node.ImageX))},{N(context.ResolveInput(node.ImageY))}";
        var path = WorkflowCalibrationPointFile.Resolve(node.PointFile);
        var (points, rotation) = WorkflowCalibrationPointFile.Append(path, context.ResolveInput(node.StartNew), line);
        context.Trace("CollectCalibrationPoint", $"已记录 {line}。", new Dictionary<string, object?> { ["File"] = path, ["Points"] = points, ["Rotation"] = rotation });
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: new WorkflowCalibrationCollectResult(path, points, rotation)));
    }
}
