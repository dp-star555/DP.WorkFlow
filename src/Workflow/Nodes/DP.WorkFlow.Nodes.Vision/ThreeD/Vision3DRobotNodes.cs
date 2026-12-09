using System.ComponentModel;
using System.Globalization;
using System.Text;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>机器人位姿文本（x y z a b c）的解析与格式化。</summary>
public static class WorkflowRobotPoseText
{
    private static readonly char[] Separators = { ' ', '\t', ',', ';' };

    /// <summary>解析 6 个数：x y z a b c（角度为度）。</summary>
    public static Pose3D Parse(string text, EEulerOrder order)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("机器人位姿为空。");
        var parts = text.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 6) throw new FormatException($"机器人位姿需要 6 个数（x y z a b c），现有 {parts.Length} 个：{text}");
        var v = parts.Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && Polyfill.IsFinite(d) ? d
            : throw new FormatException($"不是有限数：{p}")).ToArray();
        return Pose3D.FromEuler(v[0], v[1], v[2], v[3], v[4], v[5], order);
    }

    /// <summary>格式化为 x y z a b c（不变区域格式）。</summary>
    public static string Format(Pose3D pose, EEulerOrder order, int decimals = 3)
    {
        var (a, b, c) = pose.ToEuler(order);
        string f = "F" + Math.Max(0, Math.Min(10, decimals)).ToString(CultureInfo.InvariantCulture);
        return string.Join(" ", new[] { pose.X, pose.Y, pose.Z, a, b, c }.Select(v => v.ToString(f, CultureInfo.InvariantCulture)));
    }
}

/// <summary>手眼标定结果。</summary>
public sealed class WorkflowHandEyeCalibration
{
    internal WorkflowHandEyeCalibration(HandEyeResult result, string? savedPath, IReadOnlyList<string> reasons)
    {
        Result = result; SavedPath = savedPath ?? ""; Reasons = reasons;
        Samples = result.Residuals;
        CameraRow = new WorkflowPose3D(0, result.CameraPose);
    }
    [Browsable(false)] internal HandEyeResult Result { get; }
    [Browsable(false)] internal WorkflowPose3D CameraRow { get; }
    /// <summary>判定。</summary>
    [DisplayName("判定")] public bool Passed => Reasons.Count == 0;
    /// <summary>NG 原因。</summary>
    [DisplayName("NG原因")] public IReadOnlyList<string> Reasons { get; }
    /// <summary>安装方式。</summary>
    [DisplayName("安装方式")] public EHandEyeSetup Setup => Result.Setup;
    /// <summary>相机位姿：眼在手上为相机在工具中，眼在手外为相机在基座中。</summary>
    [DisplayName("相机位姿")] public Pose3D CameraPose => Result.CameraPose;
    /// <summary>相机 X。</summary>
    [DisplayName("相机X")] public double X => CameraRow.X;
    /// <summary>相机 Y。</summary>
    [DisplayName("相机Y")] public double Y => CameraRow.Y;
    /// <summary>相机 Z。</summary>
    [DisplayName("相机Z")] public double Z => CameraRow.Z;
    /// <summary>相机 A（固定轴 XYZ，度）。</summary>
    [DisplayName("相机A")] public double A => CameraRow.A;
    /// <summary>相机 B。</summary>
    [DisplayName("相机B")] public double B => CameraRow.B;
    /// <summary>相机 C。</summary>
    [DisplayName("相机C")] public double C => CameraRow.C;
    /// <summary>标定物位姿。</summary>
    [DisplayName("标定物位姿")] public Pose3D ObjectPose => Result.ObjectPose;
    /// <summary>平移误差均方根。</summary>
    [DisplayName("平移RMS")] public double TranslationRms => Result.TranslationRms;
    /// <summary>旋转误差均方根（度）。</summary>
    [DisplayName("旋转RMS(°)")] public double RotationRmsDegrees => Result.RotationRmsDegrees;
    /// <summary>转角一致性（度）。</summary>
    [DisplayName("转角不一致(°)")] public double AxisMismatchDegrees => Result.AxisMismatchDegrees;
    /// <summary>每组闭环误差（结果表格一行一组）。</summary>
    [DisplayName("各组误差")] public IReadOnlyList<HandEyeResidual> Samples { get; }
    /// <summary>平移误差最大的几组（序号从 1 数，对应数据文件里的第几组数据），便于剔除录错的组。</summary>
    [DisplayName("误差最大的组")] public string WorstSamples => string.Join("；", Samples.OrderByDescending(r => r.TranslationError).Take(5)
        .Select(r => string.Format(CultureInfo.InvariantCulture, "第 {0} 组 平移 {1:G4} 旋转 {2:G3}°", r.Index + 1, r.TranslationError, r.RotationErrorDegrees)));
    /// <summary>保存到的文件；未保存为空。</summary>
    [DisplayName("保存文件")] public string SavedPath { get; }
    /// <summary>标定文本（与保存文件内容相同）。</summary>
    [DisplayName("标定文本")] public string Text => HandEyeCalibrationText.Format(Result.Setup, Result.CameraPose);
    /// <summary>摘要。</summary>
    [DisplayName("摘要")] public string Summary => (Passed ? "OK：" : "NG：" + string.Join("；", Reasons) + "。") + Result.Summary;
}

/// <summary>
/// 手眼标定：读一个数据文件（每行 12 个数：机器人位姿 x y z a b c，标定物在相机中的位姿 x y z a b c；# 开头为注释），
/// 求相机与机器人的关系，可保存为标定文件给“位姿转机器人坐标”用。机器人要绕至少两个不平行的轴转动，建议 10~20 组、转角 10°~30°。
/// 标定物在相机中的位姿可以来自形状拟合（标准球）、表面匹配，或二维标定板位姿。
/// </summary>
[WorkflowNode("Vision3D.HandEyeCalibrate", DisplayName = "手眼标定", Category = WorkflowVision3DCategories.Robot, OutputType = typeof(WorkflowHandEyeCalibration))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class CalibrateVisionHandEyeNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode, IWorkflowPointCloudProducerNode
{
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "managed.hand-eye" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IHandEyeCalibrator), Algorithm) };
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.HandEyeCalibrate";
    /// <summary>数据文件。</summary>
    [WorkflowProperty("数据文件", "每行 12 个数（空格或逗号分隔）：机器人 x y z a b c，标定物在相机中 x y z a b c；# 开头的行忽略。", Category = "数据")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath, Filter = "标定数据|*.txt;*.csv|所有文件|*.*", DialogTitle = "选择手眼标定数据", CheckExists = true)]
    public string SamplesPath { get; set; } = string.Empty;
    /// <summary>安装方式。</summary>
    [WorkflowProperty("安装方式", "眼在手上：相机装在机器人末端；眼在手外：相机固定，标定物装在末端。", Category = "数据")]
    public EHandEyeSetup Setup { get; set; }
    /// <summary>机器人欧拉角约定。</summary>
    [WorkflowProperty("机器人欧拉角", "按机器人控制器的约定。a b c 依次是绕 X、Y、Z 的角（度）：Fanuc W/P/R 为固定轴 XYZ；KUKA 的 A/B/C 也是固定轴 XYZ 但 A 绕 Z、C 绕 X，填数时 A、C 对调。拿不准就用标定结果里的“转角不一致”检查。", Category = "数据")]
    public EEulerOrder RobotEuler { get; set; }
    /// <summary>相机位姿欧拉角约定。</summary>
    [WorkflowProperty("相机位姿欧拉角", "数据文件里相机位姿角度的约定；本软件节点输出的 A/B/C 为固定轴 XYZ。", Category = "数据", Advanced = true)]
    public EEulerOrder CameraEuler { get; set; }
    /// <summary>标定物尺寸。</summary>
    [WorkflowProperty("标定物尺寸", "优化以标定物上相距这么远的点的位置误差为准；0 为自动。", Category = "标定", Advanced = true)]
    public double ObjectSize { get; set; }
    /// <summary>保存文件。</summary>
    [WorkflowProperty("保存到", "可选：标定成功且判定 OK 时把结果写到这个文件（覆盖）。", Category = "输出")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath, Filter = "手眼标定|*.txt|所有文件|*.*", DialogTitle = "手眼标定保存到")]
    public string OutputPath { get; set; } = string.Empty;
    /// <summary>平移误差上限。</summary>
    [WorkflowProperty("平移RMS上限", "超过它判 NG（不保存）；0 表示不判。", Category = "判定")]
    public double MaxTranslationRms { get; set; } = 1;
    /// <summary>旋转误差上限。</summary>
    [WorkflowProperty("旋转RMS上限(°)", "超过它判 NG（不保存）；0 表示不判。", Category = "判定")]
    public double MaxRotationRms { get; set; } = .5;

    /// <summary>读取数据文件。</summary>
    public IReadOnlyList<HandEyeSample> ReadSamples(string path)
    {
        var samples = new List<HandEyeSample>(); int line = 0;
        foreach (var raw in File.ReadAllLines(path))
        {
            line++;
            var text = raw.Trim();
            if (text.Length == 0 || text.StartsWith("#", StringComparison.Ordinal)) continue;
            var parts = text.Split(new[] { ' ', '\t', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 12)
            {
                // 第一行允许是表头。
                if (samples.Count == 0 && parts.Any(p => !double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _))) continue;
                throw new FormatException($"第 {line} 行需要 12 个数，现有 {parts.Length} 个。");
            }
            try
            {
                samples.Add(new HandEyeSample(WorkflowRobotPoseText.Parse(string.Join(" ", parts.Take(6)), RobotEuler), WorkflowRobotPoseText.Parse(string.Join(" ", parts.Skip(6)), CameraEuler)));
            }
            catch (FormatException ex) { throw new FormatException($"第 {line} 行：{ex.Message}", ex); }
        }
        return samples;
    }

    /// <summary>判定。</summary>
    public IReadOnlyList<string> Judge(HandEyeResult result)
    {
        var reasons = new List<string>();
        if (MaxTranslationRms > 0 && !(result.TranslationRms <= MaxTranslationRms)) reasons.Add(string.Format(CultureInfo.InvariantCulture, "平移 RMS {0:G4} > {1:G4}", result.TranslationRms, MaxTranslationRms));
        if (MaxRotationRms > 0 && !(result.RotationRmsDegrees <= MaxRotationRms)) reasons.Add(string.Format(CultureInfo.InvariantCulture, "旋转 RMS {0:G4}° > {1:G4}°", result.RotationRmsDegrees, MaxRotationRms));
        return reasons;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(SamplesPath)) errors.Add("必须填写数据文件。");
        if (!Polyfill.IsDefined(Setup) || !Polyfill.IsDefined(RobotEuler) || !Polyfill.IsDefined(CameraEuler)) errors.Add("安装方式或欧拉角约定无效。");
        if (!(ObjectSize >= 0) || !Polyfill.IsFinite(ObjectSize)) errors.Add("标定物尺寸不能为负。");
        if (!(MaxTranslationRms >= 0) || !(MaxRotationRms >= 0) || !Polyfill.IsFinite(MaxTranslationRms) || !Polyfill.IsFinite(MaxRotationRms)) errors.Add("判定上限不能为负。");
        return errors;
    }
}

/// <summary>执行手眼标定；保存文件是覆盖写，重复执行结果相同。</summary>
public sealed class CalibrateVisionHandEyeNodeHandler : WorkflowSideEffectFreeNodeHandler<CalibrateVisionHandEyeNodeModel>
{
    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(CalibrateVisionHandEyeNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IHandEyeCalibrator>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(CalibrateVisionHandEyeNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var samples = node.ReadSamples(node.SamplesPath.Trim());
        var calibrated = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "managed.hand-eye",
            (IHandEyeCalibrator algorithm) => algorithm.Calibrate(samples, new HandEyeOptions { Setup = node.Setup, ObjectSize = node.ObjectSize }, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("手眼标定返回空结果。");
        var reasons = node.Judge(calibrated);
        string? saved = null;
        if (reasons.Count == 0 && !string.IsNullOrWhiteSpace(node.OutputPath))
        {
            saved = Path.GetFullPath(node.OutputPath.Trim());
            var directory = Path.GetDirectoryName(saved);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            // 先写临时文件再替换：写到一半掉电或被取消时，其他流程（位姿转换节点）读到的仍是上一份完整的标定。
            var temp = saved + ".tmp";
            File.WriteAllText(temp, HandEyeCalibrationText.Format(calibrated.Setup, calibrated.CameraPose) + Environment.NewLine, new UTF8Encoding(false));
            Polyfill.MoveFile(temp, saved, overwrite: true);
        }
        var result = new WorkflowHandEyeCalibration(calibrated, saved, reasons);
        var scene = HandEyeScene.Build(samples, calibrated, node.MaxTranslationRms);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result, projection: WorkflowVisionFrameScope.StagePointCloudScene(context, scene)));
    }
}

/// <summary>机器人坐标结果。</summary>
public sealed class WorkflowRobotPose
{
    internal WorkflowRobotPose(Pose3D pose, EEulerOrder order, int decimals)
    {
        Pose = pose; Order = order;
        (A, B, C) = pose.ToEuler(order);
        Text = WorkflowRobotPoseText.Format(pose, order, decimals);
    }
    /// <summary>基座坐标系中的位姿。</summary>
    [DisplayName("位姿")] public Pose3D Pose { get; }
    /// <summary>欧拉角约定。</summary>
    [DisplayName("欧拉角约定")] public EEulerOrder Order { get; }
    /// <summary>X。</summary>
    [DisplayName("位置X")] public double X => Pose.X;
    /// <summary>Y。</summary>
    [DisplayName("位置Y")] public double Y => Pose.Y;
    /// <summary>Z。</summary>
    [DisplayName("位置Z")] public double Z => Pose.Z;
    /// <summary>A（度）。</summary>
    [DisplayName("姿态A")] public double A { get; }
    /// <summary>B（度）。</summary>
    [DisplayName("姿态B")] public double B { get; }
    /// <summary>C（度）。</summary>
    [DisplayName("姿态C")] public double C { get; }
    /// <summary>发给机器人的文本：x y z a b c。</summary>
    [DisplayName("文本")] public string Text { get; }
    /// <summary>摘要。</summary>
    [DisplayName("摘要")] public string Summary => "机器人坐标 " + Text;
}

/// <summary>
/// 位姿转机器人坐标：把相机坐标系里的位姿（表面匹配、形状拟合、聚类、配准的结果）经手眼标定换到机器人基座坐标系，
/// 可再乘抓取偏移（工件坐标系里的抓取点与姿态），按机器人的欧拉角约定输出 x y z a b c。眼在手上需要拍照时的机器人位姿。
/// </summary>
[WorkflowNode("Vision3D.PoseToRobot", DisplayName = "位姿转机器人坐标", Category = WorkflowVision3DCategories.Robot, OutputType = typeof(WorkflowRobotPose))]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class VisionPoseToRobotNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator
{
    /// <inheritdoc/>
    public override string NodeType => "Vision3D.PoseToRobot";
    /// <summary>相机中的位姿。</summary>
    [WorkflowProperty("相机中的位姿", "绑定表面匹配、形状拟合、聚类或配准结果的位姿。", Category = "输入")]
    public WorkflowInput<Pose3D> Pose { get; set; } = WorkflowInput<Pose3D>.FromLiteral(null);
    /// <summary>标定文件。</summary>
    [WorkflowProperty("标定文件", "手眼标定保存的文件。", Category = "标定")]
    [WorkflowPropertyEditor(WorkflowPropertyEditorKeys.FilePath, Filter = "手眼标定|*.txt|所有文件|*.*", DialogTitle = "选择手眼标定文件", CheckExists = true)]
    public string CalibrationPath { get; set; } = string.Empty;
    /// <summary>拍照时机器人位姿。</summary>
    [WorkflowProperty("拍照位姿", "眼在手上时必填：拍照时机器人的 x y z a b c（文本）；可绑定通讯或变量。眼在手外不用。", Category = "输入")]
    public WorkflowInput<string> RobotPose { get; set; } = WorkflowInput<string>.FromLiteral(null);
    /// <summary>欧拉角约定。</summary>
    [WorkflowProperty("机器人欧拉角", "输入拍照位姿与输出坐标共用的欧拉角约定，与标定时一致。", Category = "输出")]
    public EEulerOrder RobotEuler { get; set; }
    /// <summary>抓取偏移。</summary>
    [WorkflowProperty("抓取偏移", "工件坐标系里的抓取位姿 x y z a b c（按机器人欧拉角约定）；全 0 表示直接用工件原点。", Category = "输出")]
    public string GraspOffset { get; set; } = "0 0 0 0 0 0";
    /// <summary>小数位数。</summary>
    [WorkflowProperty("小数位数", "输出文本的小数位数。", Category = "输出", Advanced = true)]
    public int Decimals { get; set; } = 3;

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Pose is not { Source: WorkflowValueSource.Binding, Binding: not null, LiteralValue: null }) errors.Add("相机中的位姿必须为绑定。");
        if (string.IsNullOrWhiteSpace(CalibrationPath)) errors.Add("必须填写标定文件。");
        if (RobotPose is null || RobotPose.Source == WorkflowValueSource.Binding && RobotPose.Binding is null) errors.Add("拍照位姿绑定无效。");
        if (!Polyfill.IsDefined(RobotEuler)) errors.Add("欧拉角约定无效。");
        try { WorkflowRobotPoseText.Parse(GraspOffset, Polyfill.IsDefined(RobotEuler) ? RobotEuler : EEulerOrder.FixedXYZ); } catch (FormatException ex) { errors.Add("抓取偏移：" + ex.Message); }
        if (Decimals < 0 || Decimals > 10) errors.Add("小数位数必须在0..10。");
        return errors;
    }
}

/// <summary>执行位姿转机器人坐标。</summary>
public sealed class VisionPoseToRobotNodeHandler : WorkflowSideEffectFreeNodeHandler<VisionPoseToRobotNodeModel>
{
    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(VisionPoseToRobotNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var inCamera = context.ResolveInput(node.Pose) ?? throw new InvalidOperationException("相机中的位姿为空（上游没有找到目标）。");
        var (setup, cameraPose) = HandEyeCalibrationText.Parse(File.ReadAllText(node.CalibrationPath.Trim()));
        Pose3D? robot = null;
        if (setup == EHandEyeSetup.EyeInHand)
        {
            var text = node.RobotPose.Source == WorkflowValueSource.Binding ? context.ResolveInput(node.RobotPose) : node.RobotPose.LiteralValue;
            robot = WorkflowRobotPoseText.Parse(text ?? "", node.RobotEuler);
        }
        // HandEyeResult.ToBase 的同一公式：眼在手上 基座←工具·工具←相机·相机←工件；眼在手外 基座←相机·相机←工件。
        var inBase = setup == EHandEyeSetup.EyeInHand ? robot! * cameraPose * inCamera : cameraPose * inCamera;
        var target = inBase * WorkflowRobotPoseText.Parse(node.GraspOffset, node.RobotEuler);
        var result = new WorkflowRobotPose(target, node.RobotEuler, node.Decimals);
        context.Trace("Vision3D.PoseToRobot", result.Summary);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: result));
    }
}

/// <summary>
/// 手眼标定的点云页场景（机器人基座坐标系）：灰点为各组拍照时的工具位置，彩点为各组经标定换算出的标定物位置
/// （绿：正常；红：平移误差明显大于其余组），连线为工具→相机→标定物（眼在手外为相机→标定物→工具）；坐标轴为基座、相机与标定物。
/// 各组彩点应聚在一处（眼在手上）或随工具移动（眼在手外）；离群的红点多半是那组数据录错了。
/// </summary>
internal static class HandEyeScene
{
    private const int MaxDrawnSamples = 64;
    private const int ToolColor = 0x9A9A9A, RayColor = 0x5A6B80;

    public static WorkflowPointCloudScene Build(IReadOnlyList<HandEyeSample> samples, HandEyeResult result, double maxTranslationRms)
    {
        int n = samples.Count;
        var tools = new Point3D[n]; var cameras = new Pose3D[n]; var objects = new Point3D[n]; var expected = new Pose3D[n];
        for (int i = 0; i < n; i++)
        {
            var robot = samples[i].RobotPose;
            tools[i] = robot.Translation;
            cameras[i] = result.Setup == EHandEyeSetup.EyeInHand ? robot * result.CameraPose : result.CameraPose;
            objects[i] = result.ToBase(samples[i].ObjectInCamera, robot).Translation;
            expected[i] = result.Setup == EHandEyeSetup.EyeInHand ? result.ObjectPose : robot * result.ObjectPose;
        }
        // 离群阈值：判定上限与 2 倍 RMS 取大；全部数据一样好时不会误标红。
        double limit = Math.Max(2 * result.TranslationRms, maxTranslationRms > 0 ? maxTranslationRms : 0);
        bool Outlier(int i) => i < result.Residuals.Count && result.Residuals[i].TranslationError > limit && result.Residuals[i].TranslationError > 1e-9;

        var xyz = new float[n * 2 * 3]; var rgb = new byte[n * 2 * 3];
        void Put(int at, Point3D p, int color)
        {
            xyz[at * 3] = (float)p.X; xyz[at * 3 + 1] = (float)p.Y; xyz[at * 3 + 2] = (float)p.Z;
            rgb[at * 3] = (byte)(color >> 16); rgb[at * 3 + 1] = (byte)(color >> 8); rgb[at * 3 + 2] = (byte)color;
        }
        for (int i = 0; i < n; i++)
        {
            Put(i, tools[i], ToolColor);
            Put(n + i, objects[i], Outlier(i) ? Vision3DClouds.NgColor : Vision3DClouds.OkColor);
        }
        var cloud = VisionPointCloud.Adopt(xyz, colors: rgb);
        var bounds = cloud.GetBounds();
        double diagonal = bounds is Box3D b ? Math.Sqrt(Sq(b.Max.X - b.Min.X) + Sq(b.Max.Y - b.Min.Y) + Sq(b.Max.Z - b.Min.Z)) : 0;
        double axis = diagonal > 0 && Polyfill.IsFinite(diagonal) ? diagonal / 10 : 1;

        var overlays = new List<PointCloudOverlay>();
        overlays.AddRange(PointCloudOverlay.PoseAxes(Pose3D.Identity, axis, "基座"));
        // 组数很多时只画间隔抽取的几十组，避免线框把点盖住；离群组总是画出来。
        int stride = Math.Max(1, (n + MaxDrawnSamples - 1) / MaxDrawnSamples);
        for (int i = 0; i < n; i++)
        {
            bool outlier = Outlier(i);
            if (i % stride != 0 && !outlier) continue;
            var camera = cameras[i].Translation;
            var chain = result.Setup == EHandEyeSetup.EyeInHand ? new[] { tools[i], camera, objects[i] } : new[] { camera, objects[i], tools[i] };
            overlays.Add(PointCloudOverlay.Polyline(chain, outlier ? Vision3DClouds.NgColor : RayColor, $"第 {i + 1} 组"));
            if (outlier) overlays.Add(PointCloudOverlay.Polyline(new[] { expected[i].Translation, objects[i] }, Vision3DClouds.NgColor, $"第 {i + 1} 组误差"));
            if (result.Setup == EHandEyeSetup.EyeInHand) overlays.AddRange(PointCloudOverlay.PoseAxes(cameras[i], axis / 2, $"第 {i + 1} 组相机"));
        }
        if (result.Setup == EHandEyeSetup.EyeToHand) overlays.AddRange(PointCloudOverlay.PoseAxes(result.CameraPose, axis, "相机"));
        overlays.AddRange(PointCloudOverlay.PoseAxes(expected[0], axis / 2, "标定物"));
        int outliers = Enumerable.Range(0, n).Count(Outlier);
        string caption = $"基座坐标系；灰：工具位置，绿/红：各组算出的标定物位置（红 {outliers} 组偏差大），线：" + (result.Setup == EHandEyeSetup.EyeInHand ? "工具→相机→标定物" : "相机→标定物→工具");
        return new WorkflowPointCloudScene(new WorkflowPointCloud(Guid.NewGuid().ToString("N"), string.Empty, cloud, "手眼标定"), overlays: overlays, caption: caption, coloring: EPointCloudColoring.Rgb);
    }

    private static double Sq(double v) => v * v;
}
