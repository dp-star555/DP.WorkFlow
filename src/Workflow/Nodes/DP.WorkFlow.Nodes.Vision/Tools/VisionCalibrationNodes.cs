using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>相机参数来源。</summary>
public enum EVisionCameraSource
{
    /// <summary>直接填写已标定的相机参数文本。</summary>
    [Description("相机参数")]
    Parameters = 0,
    /// <summary>从标定板图像文件夹现场标定（结果按文件缓存）。</summary>
    [Description("标定板图像")]
    CalibrationImages = 1
}

/// <summary>
/// 图像去畸变：把带镜头畸变的图像重采样成理想针孔相机的图像，输出新帧（尺寸不变）。之后的 N 点标定、测量才是线性的。
/// 相机参数可以直接填写，也可以给标定板图像文件夹由节点标定（第一次执行时标定，文件不变时复用）。
/// </summary>
[WorkflowNode("Vision.UndistortImage", DisplayName = "图像去畸变", Category = WorkflowVisionCategories.Processing, OutputType = typeof(ImageFrame))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class UndistortVisionImageNodeModel : AnalyzeVisionFrameNodeModel, IWorkflowVisionAlgorithmNode
{
    /// <summary>去畸变实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.undistort" };
    /// <summary>标定板检测实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection DetectorAlgorithm { get; set; } = new() { ImplementationId = "opencv.calibration-target" };
    /// <summary>相机标定实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection CalibratorAlgorithm { get; set; } = new() { ImplementationId = "opencv.camera-calibration" };
    /// <summary>标定图解码实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection ReaderAlgorithm { get; set; } = new() { ImplementationId = "opencv.image-read" };

    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => Source == EVisionCameraSource.Parameters
        ? new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageUndistorter), Algorithm) }
        : new[]
        {
            new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageUndistorter), Algorithm),
            new WorkflowVisionAlgorithmSlot("detector", typeof(ICalibrationTargetDetector), DetectorAlgorithm),
            new WorkflowVisionAlgorithmSlot("calibrator", typeof(ICameraCalibrator), CalibratorAlgorithm),
            new WorkflowVisionAlgorithmSlot("reader", typeof(IImageFileReader), ReaderAlgorithm)
        };

    /// <inheritdoc/>
    public override string NodeType => "Vision.UndistortImage";

    /// <summary>参数来源。</summary>
    [WorkflowProperty("参数来源", "直接填写相机参数，或用标定板图像现场标定。", Category = "相机")]
    public EVisionCameraSource Source { get; set; }
    /// <summary>相机参数文本。</summary>
    [WorkflowProperty("相机参数", "11个数，空格分隔：宽 高 fx fy cx cy k1 k2 p1 p2 k3（像素；主点用像素边界坐标，左上角像素中心为0.5）。", Category = "相机")]
    public string CameraParameters { get; set; } = string.Empty;
    /// <summary>标定图文件夹。</summary>
    [WorkflowProperty("标定图文件夹", "同一相机拍的标定板图像（至少3张找得到标定板的图，板要有不同倾斜并覆盖视野各处），与检测图同尺寸。", Category = "标定")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FolderPath)]
    public string CalibrationFolder { get; set; } = string.Empty;
    /// <summary>文件类型。</summary>
    [WorkflowProperty("文件类型", "用分号分隔图像扩展名。", Category = "标定", Advanced = true)]
    public string Extensions { get; set; } = ".png;.bmp;.tif;.tiff";
    /// <summary>标定板类型。</summary>
    [WorkflowProperty("标定板", "棋盘格（行列数指内角点数）或对称圆点阵（浅底深圆，行列数指圆点数）。", Category = "标定")]
    public ECalibrationTarget Target { get; set; }
    /// <summary>列数。</summary>
    [WorkflowProperty("列数", "每行点数，3..64。", Category = "标定")]
    public int Columns { get; set; } = 9;
    /// <summary>行数。</summary>
    [WorkflowProperty("行数", "行数，3..64。", Category = "标定")]
    public int Rows { get; set; } = 6;
    /// <summary>点间距。</summary>
    [WorkflowProperty("点间距", "相邻点间距（毫米）；只影响位姿，不影响去畸变结果。", Category = "标定")]
    public double Pitch { get; set; } = 10;
    /// <summary>畸变项。</summary>
    [WorkflowProperty("畸变项", "要估计的畸变项；工业定焦镜头一般选“径向”，广角镜头选“完整”。", Category = "标定")]
    public ECameraDistortion Distortion { get; set; } = ECameraDistortion.Radial;
    /// <summary>误差上限。</summary>
    [WorkflowProperty("误差上限", "重投影误差均方根（像素）超过它时标定视为失败，0.01..10。", Category = "标定")]
    public double MaximumRmsError { get; set; } = .5;
    /// <summary>焦距缩放。</summary>
    [WorkflowProperty("焦距缩放", "输出图焦距 = 原焦距 × 缩放，0.1..10；小于1时视野更大、四角黑边更少。", Category = "输出")]
    public double Scale { get; set; } = 1;
    /// <summary>插值。</summary>
    [WorkflowProperty("插值", "双线性更平滑；最近邻保持原灰度。", Category = "输出")]
    public EImageInterpolation Interpolation { get; set; } = EImageInterpolation.Bilinear;
    /// <summary>边界灰度。</summary>
    [WorkflowProperty("边界灰度", "原图外的输出像素填充的灰度，0..255。", Category = "输出")]
    public int Border { get; set; }

    internal string[] ExtensionList() => (Extensions ?? "").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(e => e.StartsWith(".", StringComparison.Ordinal) ? e : "." + e).ToArray();

    /// <inheritdoc/>
    public override IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = base.ValidateConfiguration().ToList();
        if (!FullImage) errors.Add("图像去畸变作用于整图，不接受矩形范围。");
        if (!Enum.IsDefined(typeof(EVisionCameraSource), Source)) errors.Add("参数来源无效。");
        if (Source == EVisionCameraSource.Parameters)
        {
            try { CameraIntrinsicsText.Parse(CameraParameters ?? ""); }
            catch (Exception ex) when (ex is FormatException or ArgumentException) { errors.Add("相机参数无效：" + ex.Message); }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(CalibrationFolder) || !Directory.Exists(CalibrationFolder)) errors.Add("标定图文件夹为空或不存在。");
            if (ExtensionList().Length == 0) errors.Add("文件类型不能为空。");
            if (Columns < 3 || Columns > 64 || Rows < 3 || Rows > 64) errors.Add("行列数必须为3..64。");
            if (double.IsNaN(Pitch) || double.IsInfinity(Pitch) || Pitch <= 0) errors.Add("点间距必须为正。");
            if (!Enum.IsDefined(typeof(ECalibrationTarget), Target) || !Enum.IsDefined(typeof(ECameraDistortion), Distortion)) errors.Add("标定板或畸变项无效。");
            if (double.IsNaN(MaximumRmsError) || MaximumRmsError < .01 || MaximumRmsError > 10) errors.Add("误差上限必须为0.01..10。");
        }
        if (double.IsNaN(Scale) || Scale < .1 || Scale > 10) errors.Add("焦距缩放必须为0.1..10。");
        if (Border < 0 || Border > 255) errors.Add("边界灰度必须为0..255。");
        return errors;
    }
}

/// <summary>执行图像去畸变。</summary>
public sealed class UndistortVisionImageNodeHandler : WorkflowSideEffectFreeNodeHandler<UndistortVisionImageNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(UndistortVisionImageNodeModel node) =>
        node.Source == EVisionCameraSource.Parameters
            ? new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageUndistorter>(), WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>() }
            : new[]
            {
                WorkflowRuntimeCapabilityRequirement.Require<IImageUndistorter>(), WorkflowRuntimeCapabilityRequirement.Require<ICalibrationTargetDetector>(),
                WorkflowRuntimeCapabilityRequirement.Require<ICameraCalibrator>(), WorkflowRuntimeCapabilityRequirement.Require<IImageFileReader>(),
                WorkflowRuntimeCapabilityRequirement.Require<IWorkflowVisionFrameScope>()
            };

    /// <inheritdoc/>
    protected override async ValueTask<NodeExecutionResult> ExecuteAsync(UndistortVisionImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var input = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        var camera = node.Source == EVisionCameraSource.Parameters
            ? CameraIntrinsicsText.Parse(node.CameraParameters)
            : (await CameraCalibrationCache.GetAsync(node, context, cancellationToken).ConfigureAwait(false)).Camera;
        using var pixels = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.undistort",
            (IImageUndistorter algorithm) => algorithm.Undistort(input.Image, camera, node.Scale, node.Interpolation, (byte)node.Border, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("图像去畸变返回空图像。");
        return VisionImageOutput.Publish(context, pixels, UndistortedSource(input.SourceId), cancellationToken);
    }

    /// <summary>去畸变图的拍摄来源：几何已改变，原相机的标定不适用，但同一相机去畸变后的图彼此一致，可以单独标定。</summary>
    public static string UndistortedSource(string sourceId) => sourceId.Length == 0 ? string.Empty : sourceId + "/去畸变";
}

/// <summary>
/// 相机标定缓存：按标定图文件清单（路径、修改时间、大小）、标定板规格和畸变项作键，最多保留四个。
/// 找不到标定板的图会被跳过；可用的图少于 3 张或误差超过上限时报错，不缓存失败结果。
/// </summary>
internal static class CameraCalibrationCache
{
    private static readonly object Gate = new();
    private static readonly LinkedList<(string Key, CameraCalibration Result)> Entries = new();
    private const int Capacity = 4;

    public static async Task<CameraCalibration> GetAsync(UndistortVisionImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken token)
    {
        if (!Directory.Exists(node.CalibrationFolder)) throw new DirectoryNotFoundException("标定图文件夹不存在：" + node.CalibrationFolder);
        var extensions = node.ExtensionList();
        var files = Directory.EnumerateFiles(node.CalibrationFolder)
            .Where(f => extensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f, StringComparer.Ordinal).Select(f => new FileInfo(f)).ToArray();
        if (files.Length == 0) throw new InvalidOperationException("标定图文件夹里没有图像。");
        string key = string.Join("|", files.Select(f => FormattableString.Invariant($"{f.FullName}:{f.LastWriteTimeUtc.Ticks}:{f.Length}")))
            + FormattableString.Invariant($"#{node.Target}#{node.Columns}#{node.Rows}#{node.Pitch:R}#{node.Distortion}#{node.MaximumRmsError:R}")
            + $"#{node.DetectorAlgorithm.ImplementationId}#{node.CalibratorAlgorithm.ImplementationId}";
        lock (Gate)
            for (var entry = Entries.First; entry is not null; entry = entry.Next)
                if (entry.Value.Key == key) { Entries.Remove(entry); Entries.AddFirst(entry); return entry.Value.Result; }
        var spec = new CalibrationTargetSpec(node.Target, node.Columns, node.Rows, node.Pitch);
        var views = new List<CalibrationTargetObservation>();
        int width = 0, height = 0;
        foreach (var file in files)
        {
            using var image = await WorkflowVisionAlgorithmInvocation.InvokeAsync(context, "reader", node.ReaderAlgorithm, "opencv.image-read",
                (IImageFileReader reader, CancellationToken cancellation) => reader.ReadAsync(file.FullName, cancellation), token).ConfigureAwait(false);
            if (views.Count == 0 && width == 0) (width, height) = (image.Info.Width, image.Info.Height);
            else if (image.Info.Width != width || image.Info.Height != height) throw new InvalidOperationException("标定图尺寸不一致：" + file.Name);
            var found = WorkflowVisionAlgorithmInvocation.Invoke(context, "detector", node.DetectorAlgorithm, "opencv.calibration-target",
                (ICalibrationTargetDetector detector) => detector.Detect(image, spec, token), token);
            if (found is not null) views.Add(found);
        }
        if (views.Count < 3) throw new InvalidOperationException($"只有 {views.Count} 张标定图找到了完整的标定板，至少需要3张。");
        var result = WorkflowVisionAlgorithmInvocation.Invoke(context, "calibrator", node.CalibratorAlgorithm, "opencv.camera-calibration",
            (ICameraCalibrator calibrator) => calibrator.Calibrate(views, width, height, node.Distortion, token), token)
            ?? throw new InvalidOperationException("相机标定返回空结果。");
        if (result.RmsError > node.MaximumRmsError)
            throw new InvalidOperationException(FormattableString.Invariant($"相机标定重投影误差 {result.RmsError:F3} 像素超过上限 {node.MaximumRmsError:G} 像素。"));
        lock (Gate)
        {
            Entries.AddFirst((key, result));
            while (Entries.Count > Capacity) Entries.RemoveLast();
        }
        return result;
    }
}
