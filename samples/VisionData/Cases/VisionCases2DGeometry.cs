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
    private const string GroupGeometry = "2D 几何构造";

    private static IEnumerable<VisionCase> GeometryCases()
    {
        var corner = T.Plate(-T.PlateWidth / 2, -T.PlateHeight / 2);
        var hole = T.Plate(T.HoleU, T.HoleV);
        var small = T.Plate(T.SmallHoleU, T.SmallHoleV);
        var foot = T.Plate(T.HoleU, -T.PlateHeight / 2);
        double centers = Math.Sqrt(Math.Pow(T.SmallHoleU - T.HoleU, 2) + Math.Pow(T.SmallHoleV - T.HoleV, 2));
        yield return new VisionCase("2D-16", GroupGeometry, "找边找孔后的几何计算",
            "测量板：两边求交得角点、量夹角、量对边距离、孔距、孔到边距离、垂足、过两孔的直线与孔的交点、手工点。",
            """
            【场景】图纸上的尺寸往往不是直接“找”出来的，而是由找到的边和孔“算”出来的：角点、孔到基准边的距离、孔距、两边夹角、对边宽度。

            【流程】读图 → 找上边、左边、下边 → 找大孔、小孔 → 两线交点（角点）→ 两线夹角 → 线线距离（上下边）→ 点点距离（孔距）→ 点线距离（孔到上边）→ 点到线垂足 → 两点连线（过两孔）→ 线圆交点（连线与大孔）→ 选点（取第 1 个交点）→ 创建点（图像坐标 320,240）。

            【原理】几何节点只做计算，不再看图像：输入都是带“来自哪一帧、哪个坐标系”的点/线/圆，所以不会把不同图的结果混在一起算。距离可选“无限长直线”或“线段”：两条拟合边总有微小夹角，无限长直线必然相交、距离为 0，所以对边宽度用“线段”模式；夹角可选锐角、方向角、有符号角。

            【看什么】角点与真值差 < 0.3 像素；夹角 ≈ 90°；上下边距离 ≈ 220；孔距 ≈ 199.06；孔到上边 ≈ 110；垂足在上边上；连线与大孔交点 2 个。

            【注意】这些节点都在“几何”插件包里（与宿主独立加载），不需要选算法；用像素单位，需要毫米时接标定（2D-18/2D-20）。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "measure", "plate.pgm"), "读测量板");
                Line(b, "top", "找上边", T.Plate(0, -T.PlateHeight / 2), 240, T.PlateAngle);
                Line(b, "left", "找左边", T.Plate(-T.PlateWidth / 2, 0), 160, T.PlateAngle - 90);
                Line(b, "bottom", "找下边", T.Plate(0, T.PlateHeight / 2), 240, T.PlateAngle + 180);
                Circle(b, "hole", "找大孔", hole, T.HoleRadius);
                Circle(b, "small", "找小孔", small, T.SmallHoleRadius);
                b.NewRow();
                var cross = b.Analyze("Vision.IntersectLines", "corner", "角点", "img");
                b.Bind(cross, "LineA", "top", "MeasuredLine"); b.Bind(cross, "LineB", "left", "MeasuredLine");
                var angle = b.Analyze("Vision.MeasureLineAngle", "angle", "夹角", "img");
                b.Bind(angle, "LineA", "top", "MeasuredLine"); b.Bind(angle, "LineB", "left", "MeasuredLine");
                var width = b.Analyze("Vision.MeasureLineDistance", "width", "上下边距离", "img");
                b.Bind(width, "A", "top", "MeasuredLine"); b.Bind(width, "B", "bottom", "MeasuredLine"); Set(width, "Mode", "Segments");
                var pitch = b.Analyze("Vision.MeasurePointDistance", "pitch", "孔距", "img");
                b.Bind(pitch, "A", "hole", "MeasuredCenter"); b.Bind(pitch, "B", "small", "MeasuredCenter");
                var toEdge = b.Analyze("Vision.MeasurePointLineDistance", "toEdge", "孔到上边", "img");
                b.Bind(toEdge, "Point", "hole", "MeasuredCenter"); b.Bind(toEdge, "Line", "top", "MeasuredLine");
                var project = b.Analyze("Vision.ProjectPointToLine", "foot", "垂足", "img");
                b.Bind(project, "Point", "hole", "MeasuredCenter"); b.Bind(project, "Line", "top", "MeasuredLine");
                b.NewRow();
                var axis = b.Analyze("Vision.GenerateLine", "axis", "过两孔的线", "img");
                b.Bind(axis, "A", "hole", "MeasuredCenter"); b.Bind(axis, "B", "small", "MeasuredCenter");
                var meet = b.Analyze("Vision.IntersectLineCircle", "meet", "连线与大孔交点", "img");
                b.Bind(meet, "Line", "axis"); b.Bind(meet, "Circle", "hole", "Fit");
                var pick = b.Analyze("Vision.SelectPoint", "pick", "取第 1 个交点", "img");
                b.Bind(pick, "Points", "meet", "Points"); Set(pick, "Index", 0);
                var mark = b.Analyze("Vision.CreatePoint", "mark", "手工点", "img");
                Set(mark, "PointX", Value(320.0)); Set(mark, "PointY", Value(240.0));
            },
            new[]
            {
                Range("corner", "X", corner.X - .3, corner.X + .3, $"角点 X（真值 {corner.X:F2}）"),
                Range("corner", "Y", corner.Y - .3, corner.Y + .3, $"角点 Y（真值 {corner.Y:F2}）"),
                Range("angle", "AcuteDegrees", 89.8, 90.2, "两边夹角"),
                Range("width", "Distance", T.PlateHeight - .3, T.PlateHeight + .3, $"上下边距离（真值 {T.PlateHeight}）"),
                Range("pitch", "Distance", centers - .2, centers + .2, $"孔距（真值 {centers:F2}）"),
                Range("toEdge", "Distance", T.PlateHeight / 2 - .3, T.PlateHeight / 2 + .3, $"孔到上边（真值 {T.PlateHeight / 2}）"),
                Range("foot", "X", foot.X - .3, foot.X + .3, $"垂足 X（真值 {foot.X:F2}）"),
                Equal("meet", "Count", 2, "线圆交点个数"),
                Produced("pick", "选点"),
                Range("mark", "ImagePosition.X", 320, 320, "手工点 X"),
            });

        double d = Math.Sqrt(Math.Pow(T.CircleBX - T.CircleAX, 2) + Math.Pow(T.CircleBY - T.CircleAY, 2));
        double along = (d * d + T.CircleAR * T.CircleAR - T.CircleBR * T.CircleBR) / (2 * d);
        double half = Math.Sqrt(T.CircleAR * T.CircleAR - along * along);
        yield return new VisionCase("2D-17", GroupGeometry, "两圆交点与自建坐标系",
            "两个重叠的圆只露出外侧圆弧：限定找圆的扫描角度分别找到两圆，求两圆交点；以两圆心建立坐标系，把交点和交点连线换算到该坐标系。",
            """
            【场景】圆弧不完整（被遮挡、只露一段）时找圆；用两个特征点（两孔、两 Mark）建立零件自己的坐标系，后续尺寸在零件坐标里表达。

            【流程】读图 → 找圆 A（只扫左半圆 90°~270°）→ 找圆 B（只扫右半圆 −90°~90°）→ 两圆交点 → 两点连线（两个交点）→ 构建坐标系（两点方式：原点 = A 圆心，X 轴指向 B 圆心）→ 点坐标变换（第 1 个交点 → 工件坐标）→ 线坐标变换（交点连线 → 工件坐标）→ 创建点（工件坐标 (0, 50)）。

            【原理】找圆的“起始角/扫描角”只在给定圆弧上布卡尺，避开重叠处的假边缘。两圆交点由圆心距 d 和两半径解析求得（相离/内含时报告无交点，相切时只有一个）。两点坐标系：原点在第一点，X 轴指向第二点，Y 轴按图像右手规则（向下为正）；“参考长度”是两点间的设计距离，局部坐标按它缩放（默认 1 表示两点距离记为 1），本例填两圆心的设计距离 130.38，局部单位就是像素。

            【看什么】两交点连线垂直于圆心连线；在工件坐标里交点的 X ≈ (d² + rA² − rB²) / 2d，|Y| ≈ 交点半弦长；创建的局部点自动换算回原图位置。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "measure", "circles.pgm"), "读两圆图");
                var a = Circle(b, "a", "找圆 A（左半）", (T.CircleAX, T.CircleAY), T.CircleAR);
                a.StartAngle = 90; a.SweepAngle = 180;
                var c = Circle(b, "b", "找圆 B（右半）", (T.CircleBX, T.CircleBY), T.CircleBR);
                c.StartAngle = -90; c.SweepAngle = 180;
                var meet = b.Analyze("Vision.IntersectCircles", "meet", "两圆交点", "img");
                b.Bind(meet, "CircleA", "a", "Fit"); b.Bind(meet, "CircleB", "b", "Fit");
                var chord = b.Analyze("Vision.GenerateLine", "chord", "交点连线", "img");
                b.Bind(chord, "A", "meet", "First"); b.Bind(chord, "B", "meet", "Second");
                b.NewRow();
                var build = b.Analyze("Vision.BuildCoordinateSystem", "frame", "两圆心坐标系", "img");
                Set(build, "Mode", "TwoPoints"); b.Bind(build, "OriginPoint", "a", "MeasuredCenter"); b.Bind(build, "DirectionPoint", "b", "MeasuredCenter");
                Set(build, "ReferenceLength", Value(Math.Round(d, 3)));
                var point = b.Analyze("Vision.TransformPoint", "local", "交点 → 工件坐标", "img");
                b.Bind(point, "Point", "meet", "First"); b.Follow(point, "frame");
                var line = b.Analyze("Vision.TransformLine", "localLine", "连线 → 工件坐标", "img");
                b.Bind(line, "Line", "chord"); b.Follow(line, "frame");
                var created = b.Analyze("Vision.CreatePoint", "created", "工件坐标点 (0,50)", "img");
                Set(created, "PointX", Value(0.0)); Set(created, "PointY", Value(50.0)); Set(created, "Space", "Local"); b.Follow(created, "frame");
            },
            new[]
            {
                Equal("meet", "Count", 2, "交点个数"),
                Range("local", "LocalPosition.X", along - .3, along + .3, $"交点工件 X（理论 {along:F2}）"),
                Near("交点工件 |Y|", r => Math.Abs(r.Number("local", "LocalPosition.Y")), half, .3),
                Produced("localLine", "连线坐标变换"),
                Produced("created", "工件坐标点"),
            });
    }

    private static FindVisionLineNodeModel Line(VisionCaseBuilder b, string key, string title, (double X, double Y) center, double length, double angle)
    {
        var line = b.Analyze<FindVisionLineNodeModel>("Vision.FindLine", key, title, "img");
        line.Regions = new() { Rect(title, center.X, center.Y, length, 40, angle) };
        line.Polarity = ECaliperPolarity.Rising;
        return line;
    }

    private static FindVisionCircleNodeModel Circle(VisionCaseBuilder b, string key, string title, (double X, double Y) center, double radius)
    {
        var circle = b.Analyze<FindVisionCircleNodeModel>("Vision.FindCircle", key, title, "img");
        circle.Regions = new() { Ellipse(title, center.X + 1.5, center.Y - 1.5, 2 * radius, 2 * radius) };
        circle.SearchLength = 10; circle.CaliperCount = 24;
        return circle;
    }
}
