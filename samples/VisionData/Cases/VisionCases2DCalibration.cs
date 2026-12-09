using System.IO;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.Tools;
using static DP.WorkFlow.Samples.Cases.VisionCaseBuilder;
using static DP.WorkFlow.Samples.Cases.VisionCaseCheck;
using T = DP.WorkFlow.Samples.Cases.VisionCaseTruth;

namespace DP.WorkFlow.Samples.Cases;

public static partial class VisionCaseLibrary
{
    private const string GroupCalibration = "2D 标定与对位";

    /// <summary>九点标定“机械真值”：四个角点的图像 ↔ 机械坐标，并带旋转轨迹（绕机械 (100,50) 转 0/30/60°）。</summary>
    private static SolveVisionCalibrationNodeModel Truth(VisionCaseBuilder b, string key, string title)
    {
        var truth = b.Add<SolveVisionCalibrationNodeModel>("Vision.SolveCalibration", key, title);
        foreach (var (x, y) in new[] { (100.0, 80.0), (540.0, 80.0), (540.0, 400.0), (100.0, 400.0) })
        {
            var (wx, wy) = T.Machine(x, y);
            truth.Points.Add(new WorkflowCalibrationSample { SourceX = x, SourceY = y, TargetX = wx, TargetY = wy });
        }
        foreach (double angle in new[] { 0.0, 30, 60 })
        {
            double t = angle * Math.PI / 180;
            truth.RotationSamples.Add(new WorkflowCalibrationSample { TargetX = 100 + 10 * Math.Cos(t), TargetY = 50 + 10 * Math.Sin(t) });
        }
        return truth;
    }

    private static IEnumerable<VisionCase> CalibrationCases()
    {
        var (probeX, probeY) = T.Machine(400, 300);
        yield return new VisionCase("2D-18", GroupCalibration, "九点标定：循环采点、求解、映射",
            "Mark 依次出现在 9 个位置：循环里定位 Mark、记录“图像点 ↔ 轴坐标”，循环结束后用点文件求标定，再把任意像素点换成机械坐标。",
            """
            【场景】相机装在机械手/XY 平台旁边，需要把像素坐标换成机械坐标（抓取、点胶、对位）。九点标定：让平台带着 Mark 走 3×3 九个位置，每个位置拍一张，记下 Mark 的像素位置和此时的轴坐标。

            【流程】读 Mark 模板 → 求解仿射标定（“模拟轴”：用已知真值代替 PLC 读回的轴坐标）→ 循环 9 次：[逐张读图 → 模板定位 Mark → 映射标定坐标（得到此时的轴坐标）→ 数值比较（第 1 圈？）→ 标定点采集（第 1 圈先清空文件）] → 标定（点文件方式，相似变换）→ 映射到世界坐标（数值输入：像素 400, 300）。

            【原理】相似变换 = 等比缩放 + 旋转 + 平移（允许镜像：图像 Y 向下、机械 Y 向上）；仿射再允许两轴不同缩放和错切；透视用于相机与平面不平行。至少 2/3/4 个点，点越多、分布越广越准，残差（RMS）可用来判断有没有点记错。标定点采集每次追加一行，“清空后写入”绑定“是否第 1 圈”，开始新一轮标定。

            【看什么】点文件里 9 行；标定 RMS 很小（像素定位误差 × 当量）；(400,300) 映射结果与真值差 < 0.02 mm。

            【实际使用】把“映射标定坐标（模拟轴）”换成读 PLC 当前轴位置的节点即可；旋转中心标定在“求解仿射标定/标定”的旋转轨迹点里给（平台转 3 个以上角度时同一 Mark 的位置）。
            """,
            b =>
            {
                b.Image("tpl", b.Data("2d", "nine-template", "mark.pgm"), "读 Mark 模板");
                Truth(b, "axisTruth", "模拟轴（真值标定）");
                var loop = b.Add<LoopNodeModel>("Loop", "loop", "走 9 个点");
                loop.Iterations = 9;
                b.After("loop", WorkflowPorts.Loop);
                b.NewRow();
                var img = b.Folder("img", b.Data("2d", "nine"), "逐张读图"); img.RestartFolderEachRun = true;
                var locate = b.Analyze<LocateVisionTemplatePoseNodeModel>("Vision.LocateTemplatePose", "mark", "定位 Mark", "img");
                locate.Template = b.From<ImageFrame>("tpl"); locate.MinimumScore = .8;
                var axis = b.Add<MapVisionCoordinateNodeModel>("Vision.MapCoordinate", "axis", "此时轴坐标（模拟）");
                axis.Calibration = b.From<IPlaneTransform>("axisTruth"); axis.X = b.From<double>("mark", "CenterX"); axis.Y = b.From<double>("mark", "CenterY");
                var first = b.Add<ValueCompareNodeModel>("ValueCompare", "first", "第 1 圈？");
                first.Left = b.From<string?>("loop", "CurrentIteration"); first.Right = Value<string?>("1");
                b.After("first", WorkflowPorts.True);
                var collect = b.Add<CollectVisionCalibrationPointNodeModel>("Vision.CollectCalibrationPoint", "collect", "标定点采集");
                b.Connect("first", WorkflowPorts.False, "collect");
                collect.PointFile = b.Data("output", "nine-points.csv"); collect.StartNew = b.From<bool>("first", "Value");
                collect.ImageX = b.From<double>("mark", "CenterX"); collect.ImageY = b.From<double>("mark", "CenterY");
                collect.WorldX = b.From<double>("axis", "X"); collect.WorldY = b.From<double>("axis", "Y");
                b.Connect("collect", WorkflowPorts.Success, "loop");
                b.After("loop", WorkflowPorts.Completed);
                b.NewRow();
                var calibrate = b.Add<CalibrateVisionWorldNodeModel>("Vision.Calibrate", "calib", "九点标定");
                calibrate.PointSource = EVisionCalibrationPointSource.File; calibrate.PointFile = b.Data("output", "nine-points.csv");
                calibrate.Model = ECalibrationModel.Similarity; calibrate.ImageWidth = 640; calibrate.ImageHeight = 480;
                var map = b.Add<MapVisionToWorldNodeModel>("Vision.MapToWorld", "world", "像素 (400,300) → 机械");
                map.Calibration = b.From<VisionCalibration>("calib"); map.Input = EVisionWorldMapInput.Numbers; map.X = Value(400.0); map.Y = Value(300.0);
            },
            new[]
            {
                Range("world", "X", probeX - .02, probeX + .02, $"机械 X（真值 {probeX:F3}）"),
                Range("world", "Y", probeY - .02, probeY + .02, $"机械 Y（真值 {probeY:F3}）"),
                Equal("collect", "PointCount", 9, "点文件里的点数"),
            });

        var align = new List<VisionCaseCheck>();
        for (int i = 0; i < T.Poses.Length; i++)
        {
            var (dx, dy, dt) = Alignment(T.Poses[i], T.Poses[0]);
            align.Add(Range("align", "DeltaX", dx - .03, dx + .03, $"第 {i + 1} 张 X 补偿（理论 {dx:F3} mm）", i));
            align.Add(Range("align", "DeltaY", dy - .03, dy + .03, $"第 {i + 1} 张 Y 补偿（理论 {dy:F3} mm）", i));
            align.Add(Range("align", "DeltaAngle", dt - .3, dt + .3, $"第 {i + 1} 张 θ 补偿（理论 {dt:F2}°）", i));
        }
        yield return new VisionCase("2D-19", GroupCalibration, "对位纠偏（XYθ）",
            "零件以第 1 张图的位姿为示教目标；后两张偏移并旋转，模板定位后经标定换成机械坐标，求平台要走的 X、Y、θ。",
            """
            【场景】贴合、组装、上下料前的对位：相机看到当前零件位置，平台补偿后回到示教位置。

            【流程】读模板 → 求解仿射标定（含旋转中心）→ 逐张读图 → 模板定位 → 对位计算（单点 + 角度；目标 = 示教位姿 300, 230, 0°）。

            【原理】当前特征和目标特征都用标定换成机械坐标；平台先绕旋转中心转 dθ，再平移 (dX, dY) 使两者重合。旋转中心由“旋转轨迹点”拟合：平台转几个角度时同一点的机械坐标在一个圆上，圆心就是旋转中心。图像 Y 向下、机械 Y 向上时，图像里的顺时针在机械坐标里是逆时针，节点自动处理；平台 θ 正方向与机械坐标相反时勾“θ 轴反向”。

            【看什么】第 1 张补偿全为 0；第 2、3 张补偿量与理论值差 < 0.03 mm、< 0.3°。

            【扩展】UVW / XXY 平台在“平台轴”里填各轴作用点和方向，输出各轴位移；两点模式（两个 Mark）还会检查两点距离差（来料尺寸异常时报错）。
            """,
            b =>
            {
                b.Image("tpl", b.Data("2d", "template", "template.pgm"), "读模板图");
                Truth(b, "calib", "标定（含旋转中心）");
                b.Folder("img", b.Data("2d", "pose"), "逐张读图");
                var locate = b.Analyze<LocateVisionTemplatePoseNodeModel>("Vision.LocateTemplatePose", "locate", "模板定位", "img");
                locate.Template = b.From<ImageFrame>("tpl"); locate.MinimumScore = .8;
                locate.MinimumAngleRadians = -30 * Math.PI / 180; locate.MaximumAngleRadians = 30 * Math.PI / 180;
                var alignment = b.Add<ComputeVisionAlignmentNodeModel>("Vision.ComputeAlignment", "align", "对位计算");
                alignment.Calibration = b.From<IPlaneTransform>("calib"); alignment.Mode = EVisionAlignmentMode.PointAngle;
                alignment.X1 = b.From<double>("locate", "CenterX"); alignment.Y1 = b.From<double>("locate", "CenterY"); alignment.Angle = b.From<double>("locate", "AngleDegrees");
                alignment.TargetX1 = Value(T.Poses[0].X); alignment.TargetY1 = Value(T.Poses[0].Y); alignment.TargetAngle = Value(T.Poses[0].Angle);
            }, align, runs: T.Poses.Length);

        var (cx, cy) = T.BoardCorner(T.BoardColumns - 1, T.BoardRows - 1);
        double far = (T.BoardColumns - 1) * T.BoardPitch, down = (T.BoardRows - 1) * T.BoardPitch;
        string lens = FormattableString.Invariant($"640 480 {T.LensF} {T.LensF} 320 240 {T.LensK1} 0 0 0 0");
        yield return new VisionCase("2D-20", GroupCalibration, "标定板标定与镜头畸变校正",
            "棋盘格（9×6 内角点、5 mm）一张图完成像素→毫米标定；桶形畸变的网格图用镜头参数去畸变后，边缘直线重新变直。",
            """
            【场景】不需要运动平台的测量（尺寸单位换成 mm）：把标定板放在测量平面上拍一张即可。广角/短焦镜头的桶形畸变会让边缘的直线变弯，测量前要校正。

            【流程】上排：读标定板图 → 标定（标定板方式：棋盘格 9 列 6 行内角点，间距 5 mm）→ 创建点（右下内角点的像素位置）→ 映射到世界坐标。下排：读畸变网格图 → 找线（原图，右侧竖线）→ 图像去畸变（镜头参数）→ 找线（校正后，同一条线）。

            【原理】标定板方式自动找角点并按行列编号，世界原点在左上内角点，X 沿行、Y 沿列，然后拟合像素→毫米映射。去畸变用针孔相机模型：fx fy（焦距，像素）、cx cy（主点）、k1 k2 k3（径向）、p1 p2（切向）；本例 k1 = −0.25（桶形）。参数可以由“标定图文件夹”方式现场求得（多张不同姿态的标定板图）。

            【看什么】右下角点映射为 (40, 25) mm（误差 < 0.05）；原图上的竖线拟合残差明显（弯曲），校正后残差 < 0.15 像素，位置回到 x ≈ 557（理想直线 560 的左边缘）。

            【注意】标定板要平、要放在被测平面同一高度；镜头参数与分辨率绑定，换镜头、调焦后要重标。
            """,
            b =>
            {
                b.Image("board", b.Data("2d", "calib", "board.pgm"), "读标定板图");
                var calibrate = b.Add<CalibrateVisionWorldNodeModel>("Vision.Calibrate", "calib", "标定板标定");
                calibrate.PointSource = EVisionCalibrationPointSource.Board; calibrate.Frame = b.From<ImageFrame>("board");
                calibrate.Target = ECalibrationTarget.Chessboard; calibrate.Columns = T.BoardColumns; calibrate.Rows = T.BoardRows; calibrate.Pitch = T.BoardPitch;
                calibrate.Model = ECalibrationModel.Affine;
                var corner = b.Analyze("Vision.CreatePoint", "corner", "右下内角点", "board");
                Set(corner, "PointX", Value(Math.Round(cx, 3))); Set(corner, "PointY", Value(Math.Round(cy, 3)));
                var map = b.Add<MapVisionToWorldNodeModel>("Vision.MapToWorld", "world", "换成毫米");
                map.Calibration = b.From<VisionCalibration>("calib"); map.Input = EVisionWorldMapInput.Point; map.Point = b.From<VisionPoint>("corner");
                b.NewRow();
                b.Image("img", b.Data("2d", "calib", "distorted.pgm"), "读畸变网格");
                var before = b.Analyze<FindVisionLineNodeModel>("Vision.FindLine", "before", "找线（原图）", "img");
                before.Regions = new() { Rect("竖线", 552, 240, 300, 40, -90) }; before.Polarity = ECaliperPolarity.Falling; before.DistanceThreshold = 5;
                var undistort = b.Analyze<UndistortVisionImageNodeModel>("Vision.UndistortImage", "undistort", "去畸变", "img");
                undistort.Source = EVisionCameraSource.Parameters; undistort.CameraParameters = lens;
                var after = b.Analyze<FindVisionLineNodeModel>("Vision.FindLine", "after", "找线（校正后）", "undistort");
                after.Regions = new() { Rect("竖线", 560, 240, 300, 40, -90) }; after.Polarity = ECaliperPolarity.Falling; after.DistanceThreshold = 5;
            },
            new[]
            {
                Range("world", "X", far - .05, far + .05, $"右下角点世界 X（{far} mm）"),
                Range("world", "Y", down - .05, down + .05, $"右下角点世界 Y（{down} mm）"),
                Range("before", "RmsError", .5, 10, "原图竖线拟合残差（弯曲）"),
                Range("after", "RmsError", 0, .15, "校正后竖线拟合残差"),
            });
    }

    /// <summary>对位理论值：当前/目标图像位姿 → 机械坐标下绕旋转中心 (100,50) 的补偿。</summary>
    private static (double X, double Y, double Angle) Alignment((double X, double Y, double Angle) current, (double X, double Y, double Angle) target)
    {
        var p = T.Machine(current.X, current.Y);
        var q = T.Machine(target.X, target.Y);
        double dt = -(target.Angle - current.Angle);
        double t = dt * Math.PI / 180, ux = p.X - 100, uy = p.Y - 50;
        double rx = 100 + ux * Math.Cos(t) - uy * Math.Sin(t), ry = 50 + ux * Math.Sin(t) + uy * Math.Cos(t);
        return (q.X - rx, q.Y - ry, dt);
    }
}
