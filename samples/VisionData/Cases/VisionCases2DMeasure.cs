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
    private const string GroupLocate = "2D 定位与测量";

    private static IEnumerable<VisionCase> MeasureCases()
    {
        var poseChecks = new List<VisionCaseCheck>();
        for (int i = 0; i < T.Poses.Length; i++)
        {
            var (x, y, angle) = T.Poses[i];
            var (hx, hy) = Rotate(x, y, angle, -35, -20);
            int run = i;
            poseChecks.Add(Range("locate", "CenterX", x - .5, x + .5, $"第 {i + 1} 张定位 X（真值 {x}）", run));
            poseChecks.Add(Range("locate", "CenterY", y - .5, y + .5, $"第 {i + 1} 张定位 Y（真值 {y}）", run));
            poseChecks.Add(Range("locate", "AngleDegrees", angle - .3, angle + .3, $"第 {i + 1} 张角度（真值 {angle}°）", run));
            poseChecks.Add(Range("hole", "MeasuredCenter.ImagePosition.X", hx - .5, hx + .5, $"第 {i + 1} 张随动找圆 X（真值 {hx:F1}）", run));
            poseChecks.Add(Range("notch", "Mean", 0, 100, $"第 {i + 1} 张随动区域落在缺口上（暗）", run));
        }
        yield return new VisionCase("2D-12", GroupLocate, "模板定位 + 坐标系随动",
            "零件在 3 张图里平移并旋转（0°、12°、−20°）：模板定位求位姿，建立工件坐标系，找圆和检测区跟着零件走。",
            """
            【场景】产品在视野里位置、角度不固定（来料、传送带、治具间隙），后面的测量框和检测区要跟着产品走。

            【流程】读模板图 → 逐张读场景图 → 模板定位（角度范围 ±30°，最低分 0.8）→ 构建本帧坐标系（模板方式）→ 找圆（ROI 画在工件坐标里，随动）→ 灰度统计（缺口区域，随动）。

            【原理】模板定位在图像金字塔上由粗到精搜索平移、角度（可选缩放），给出模板中心在当前图中的位置和角度、匹配分数。坐标系节点把这个位姿变成“工件坐标系”；随动节点的 ROI 用工件坐标（以模板中心为原点、沿零件方向）表示，每帧按当前位姿换算到图像上。

            【看什么】三张图的定位 X/Y 与真值差 < 0.5 像素、角度差 < 0.3°；找圆的圆心随零件移动；缺口区域三张都落在暗的缺口上。打开节点窗口能看到 ROI 随零件旋转。

            【参数】角度范围越大越慢，按实际来料范围设；步长默认 1°，结果会再做亚像素/亚角度细化。最低分按“最差合格品”的分数留余量。模板选有特征、不对称的区域，避免对称导致角度歧义。
            """,
            b =>
            {
                b.Image("tpl", b.Data("2d", "template", "template.pgm"), "读模板图");
                b.Folder("img", b.Data("2d", "pose"), "逐张读场景图");
                var locate = b.Analyze<LocateVisionTemplatePoseNodeModel>("Vision.LocateTemplatePose", "locate", "模板定位", "img");
                locate.Template = b.From<ImageFrame>("tpl"); locate.MinimumScore = .8;
                locate.MinimumAngleRadians = -30 * Math.PI / 180; locate.MaximumAngleRadians = 30 * Math.PI / 180;
                var build = b.Analyze("Vision.BuildCoordinateSystem", "part", "工件坐标系", "img");
                Set(build, "Mode", "Template"); b.Bind(build, "Template", "locate");
                b.NewRow();
                var hole = b.Analyze<FindVisionCircleNodeModel>("Vision.FindCircle", "hole", "找圆孔（随动）", "img");
                hole.Regions = new() { Ellipse("孔", -35, -20, 32, 32) }; hole.SearchLength = 10; hole.CaliperCount = 16;
                b.Follow(hole, "part");
                var notch = b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "notch", "缺口灰度（随动）", "img");
                notch.Regions = new() { Rect("缺口", 45, -32, 20, 16) };
                b.Follow(notch, "part");
            }, poseChecks, runs: T.Poses.Length);

        var (slotX, slotY) = T.Plate(T.SlotU, T.SlotV);
        double a = T.PlateAngle * Math.PI / 180;
        yield return new VisionCase("2D-13", GroupLocate, "卡尺测宽与鲁棒拟合",
            "一把卡尺测槽宽（边缘对）；三把卡尺找板上边缘点拟合直线；八把径向卡尺找孔边拟合圆。",
            """
            【场景】精确测量某个位置的宽度、间距、边缘位置，或者自己布置卡尺采样点再拟合几何形状。

            【流程】读图 → 卡尺（边缘对，跨槽）→ 三把卡尺（板上边缘）→ 鲁棒拟合直线 → 八把径向卡尺（大孔边缘）→ 鲁棒拟合圆。

            【原理】卡尺沿扫描线取灰度剖面（带宽内平均以抑制噪声），求一阶导数，在梯度极值处按抛物线插值得到亚像素边缘。边缘对模式找“先下降后上升”（或相反）的一对边，宽度 = 两边距离。鲁棒拟合（RANSAC + 最小二乘精化）用距离阈值剔除离群点：某把卡尺落在毛刺或脏污上也不影响结果。

            【看什么】槽宽 ≈ 24.6 像素（误差 < 0.3）；拟合直线角度 ≈ 4°；拟合圆半径 ≈ 45.5、内点 8 个。

            【参数】扫描方向决定极性（由暗到亮为上升）；带宽越大越抗噪但对倾斜边越敏感；最小梯度过滤弱边；对宽度范围限制边缘对，排除干扰边。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "measure", "plate.pgm"), "读测量板");
                var slot = b.Analyze<MeasureVisionCaliperNodeModel>("Vision.MeasureCaliper", "slot", "槽宽卡尺", "img");
                slot.StartX = slotX - 40 * Math.Cos(a); slot.StartY = slotY - 40 * Math.Sin(a); slot.EndX = slotX + 40 * Math.Cos(a); slot.EndY = slotY + 40 * Math.Sin(a);
                slot.EdgeMode = EVisionCaliperEdgeMode.Pair; slot.MinimumPairWidth = 10; slot.MaximumPairWidth = 40; slot.HalfWidth = 4;
                for (int i = 0; i < 3; i++)
                {
                    var (ex, ey) = T.Plate(-120 + i * 110, -T.PlateHeight / 2);
                    var c = b.Analyze<MeasureVisionCaliperNodeModel>("Vision.MeasureCaliper", "edge" + i, $"上边卡尺{i + 1}", "img");
                    c.StartX = ex + 20 * Math.Sin(a); c.StartY = ey - 20 * Math.Cos(a); c.EndX = ex - 20 * Math.Sin(a); c.EndY = ey + 20 * Math.Cos(a);
                    c.HalfWidth = 3; c.Polarity = ECaliperPolarity.Rising;
                }
                var line = b.Analyze<FitVisionRobustLineNodeModel>("Vision.FitRobustLine", "line", "拟合直线", "img");
                line.Samples = Enumerable.Range(0, 3).Select(i => b.From<VisionCaliperMeasurement>("edge" + i)).ToList();
                b.NewRow();
                var (hx, hy) = T.Plate(T.HoleU, T.HoleV);
                for (int i = 0; i < 8; i++)
                {
                    double t = i * Math.PI / 4;
                    var c = b.Analyze<MeasureVisionCaliperNodeModel>("Vision.MeasureCaliper", "arc" + i, $"孔边卡尺{i + 1}", "img");
                    c.StartX = hx + 30 * Math.Cos(t); c.StartY = hy + 30 * Math.Sin(t); c.EndX = hx + 60 * Math.Cos(t); c.EndY = hy + 60 * Math.Sin(t);
                    c.HalfWidth = 2; c.Polarity = ECaliperPolarity.Rising;
                }
                var circle = b.Analyze<FitVisionRobustCircleNodeModel>("Vision.FitRobustCircle", "circle", "拟合圆", "img");
                circle.Samples = Enumerable.Range(0, 8).Select(i => b.From<VisionCaliperMeasurement>("arc" + i)).ToList();
            },
            new[]
            {
                Range("slot", "Width", T.SlotWidth - .3, T.SlotWidth + .3, $"槽宽（真值 {T.SlotWidth}）"),
                LineAngle("line", "A", "B", T.PlateAngle, .2, $"拟合直线角度（真值 {T.PlateAngle}°）"),
                Range("circle", "Radius", T.HoleRadius - .2, T.HoleRadius + .2, $"孔半径（真值 {T.HoleRadius}）"),
                Equal("circle", "InlierCount", 8, "拟合圆内点"),
            });

        var (holeX, holeY) = T.Plate(T.HoleU, T.HoleV);
        var (smallX, smallY) = T.Plate(T.SmallHoleU, T.SmallHoleV);
        yield return new VisionCase("2D-14", GroupLocate, "找线、找圆、找矩形与亚像素轮廓",
            "在测量板上找上边线、大孔圆、整块板的矩形，并提取小孔的亚像素轮廓。",
            """
            【场景】最常用的三个“找形状”工具：边线位置/角度、孔的圆心半径、矩形零件的中心尺寸角度。

            【流程】读图 → 找线（搜索框跨上边）→ 找圆（期望圆在大孔上）→ 找矩形（期望矩形 = 整块板）→ 轮廓提取（小孔附近，Canny 双阈值）。

            【原理】这三个节点都是“自动布置一组卡尺 + 鲁棒拟合”：找线沿搜索框均匀排卡尺；找圆沿期望圆排径向卡尺；找矩形在四条边上各排卡尺，每边拟合直线，相邻边求交得四角。轮廓提取用 Canny 找边缘像素并亚像素化，输出有序轮廓点。

            【看什么】线角度 ≈ 4°；圆半径 ≈ 45.5；矩形宽 ≈ 360、高 ≈ 220、角度 ≈ 4°；轮廓提取找到小孔轮廓（≥ 1 条）。

            【参数】搜索框/期望形状给个大致位置即可，“搜索长度”覆盖位置偏差；边缘选择（第一个/最强/最后一个）用于有多条边时挑出想要的那条；忽略个数 = 允许丢弃的最差点数。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "measure", "plate.pgm"), "读测量板");
                var (tx, ty) = T.Plate(0, -T.PlateHeight / 2);
                var line = b.Analyze<FindVisionLineNodeModel>("Vision.FindLine", "line", "找上边线", "img");
                line.Regions = new() { Rect("上边", tx, ty, 240, 40, T.PlateAngle) };
                line.Polarity = ECaliperPolarity.Rising;
                var circle = b.Analyze<FindVisionCircleNodeModel>("Vision.FindCircle", "circle", "找大孔", "img");
                circle.Regions = new() { Ellipse("大孔", holeX + 2, holeY - 2, 90, 90) }; circle.SearchLength = 12; circle.CaliperCount = 24;
                var rect = b.Analyze<FindVisionRectangleNodeModel>("Vision.FindRectangle", "rect", "找板", "img");
                rect.Regions = new() { Rect("板", T.PlateX, T.PlateY, T.PlateWidth - 6, T.PlateHeight + 6, T.PlateAngle - 1) };
                rect.SearchLength = 16; rect.CaliperCount = 8;
                var contours = b.Analyze<ExtractVisionContoursNodeModel>("Vision.ExtractContours", "contours", "小孔轮廓", "img");
                contours.Regions = new() { Rect("小孔", smallX, smallY, 70, 70) };
            },
            new[]
            {
                Range("line", "AngleDegrees", T.PlateAngle - .2, T.PlateAngle + .2, $"线角度（真值 {T.PlateAngle}°）"),
                Range("circle", "Radius", T.HoleRadius - .2, T.HoleRadius + .2, $"圆半径（真值 {T.HoleRadius}）"),
                Range("rect", "Width", T.PlateWidth - .5, T.PlateWidth + .5, $"矩形宽（真值 {T.PlateWidth}）"),
                Range("rect", "Height", T.PlateHeight - .5, T.PlateHeight + .5, $"矩形高（真值 {T.PlateHeight}）"),
                Range("contours", "TotalLength", 136, 144, "小孔轮廓长度（2π·22.25 ≈ 139.8）"),
            });

        yield return new VisionCase("2D-15", GroupLocate, "测量组：一个节点测多项",
            "同一张图上用一个“测量组”节点同时找上边线、大孔、小孔和整块板，每项结果可单独绑定。",
            """
            【场景】一个工位要测十几个尺寸时，每项一个节点会让流程很长；测量组把同一张图、同一坐标系下的找线/找圆/找矩形放进一个节点，统一显示、统一判定。

            【流程】读图 → 测量组（4 项：上边线、大孔、小孔、板）。

            【原理】每一项就是一个完整的找线/找圆/找矩形配置，共用节点的输入图和坐标系（随动时整组一起走）。失败策略：全部必须找到，或允许部分失败（失败项列在结果里）。结果的每一项可以被下游的几何节点按名称绑定。

            【看什么】4 项全部找到；节点窗口里每项一个颜色，结果表逐项列出。

            【注意】测量组里的项不能再单独设坐标系；需要不同坐标系的项请拆到不同的测量组。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "measure", "plate.pgm"), "读测量板");
                var group = b.Analyze<MeasureVisionGroupNodeModel>("Vision.MeasureGroup", "group", "测量组", "img");
                var (tx, ty) = T.Plate(0, -T.PlateHeight / 2);
                var top = VisionMeasureItem.Create(EVisionMeasureKind.Line, "上边线");
                top.Line!.Regions = new() { Rect("上边", tx, ty, 240, 40, T.PlateAngle) }; top.Line.Polarity = ECaliperPolarity.Rising;
                var big = VisionMeasureItem.Create(EVisionMeasureKind.Circle, "大孔");
                big.Circle!.Regions = new() { Ellipse("大孔", holeX, holeY, 90, 90) }; big.Circle.SearchLength = 12; big.Circle.CaliperCount = 24;
                var small = VisionMeasureItem.Create(EVisionMeasureKind.Circle, "小孔");
                small.Circle!.Regions = new() { Ellipse("小孔", smallX, smallY, 44, 44) }; small.Circle.SearchLength = 8; small.Circle.CaliperCount = 16;
                var plate = VisionMeasureItem.Create(EVisionMeasureKind.Rectangle, "板");
                plate.Rectangle!.Regions = new() { Rect("板", T.PlateX, T.PlateY, T.PlateWidth, T.PlateHeight, T.PlateAngle) };
                plate.Rectangle.SearchLength = 16; plate.Rectangle.CaliperCount = 8;
                group.Items = new() { top, big, small, plate };
            },
            new[]
            {
                Equal("group", "AllFound", true, "全部找到"),
                Equal("group", "FoundCount", 4, "找到项数"),
            });
    }

    private static (double X, double Y) Rotate(double cx, double cy, double angleDegrees, double u, double v)
    {
        double a = angleDegrees * Math.PI / 180;
        return (cx + u * Math.Cos(a) - v * Math.Sin(a), cy + u * Math.Sin(a) + v * Math.Cos(a));
    }
}
