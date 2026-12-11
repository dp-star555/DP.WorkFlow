using System.IO;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>常用三维应用案例（3D-08 起）的已知真值：生成数据用它，检查项也拿它比对。单位 mm。</summary>
public static class VisionCase3DTruth
{
    /// <summary>深度图像素间距。</summary>
    public const double Pixel = .05;
    /// <summary>锡膏：焊盘中心（像素）、尺寸（像素）、正常厚度；第 3 块少锡（厚度一半），第 6 块漏印。</summary>
    public static readonly (int X, int Y)[] PasteCenters = { (80, 100), (160, 100), (240, 100), (320, 100), (80, 200), (160, 200), (240, 200), (320, 200) };
    /// <summary>锡膏尺寸（像素）。</summary>
    public const int PasteWidth = 24, PasteHeight = 16;
    /// <summary>锡膏正常厚度。</summary>
    public const double PasteThickness = .12;
    /// <summary>正常锡膏体积（mm³）= 1.2 × 0.8 × 0.12。</summary>
    public const double PasteVolume = PasteWidth * Pixel * PasteHeight * Pixel * PasteThickness;
    /// <summary>板翘曲：两块板的翘曲量（中心到角的高度差）。</summary>
    public static readonly double[] Warps = { .04, .20 };
    /// <summary>元件：中心（像素），尺寸 40×24 像素（2.0×1.2 mm），正常高度 0.8；第 2 个缺件，第 5 个一端翘起 0.4，第 6 个错件（高 0.5）。</summary>
    public static readonly (int X, int Y)[] ChipCenters = { (80, 90), (200, 90), (320, 90), (80, 210), (200, 210), (320, 210) };
    /// <summary>元件尺寸（像素）。</summary>
    public const int ChipWidth = 40, ChipHeight = 24;
    /// <summary>元件正常高度。</summary>
    public const double ChipThickness = .8;
    /// <summary>胶线：y = 100 像素，x 40..360，抛物线截面高 0.6、宽 1.5 mm；x 220..240 断胶。</summary>
    public const double BeadHeight = .6, BeadHalfWidthPixels = 15;
    /// <summary>胶线起止与断胶位置（像素）。</summary>
    public const int BeadStart = 40, BeadEnd = 360, BreakStart = 220, BreakEnd = 240;
    /// <summary>胶量（mm³）= 截面积（2/3 × 高 × 宽）× 有胶长度。</summary>
    public const double BeadVolume = 2.0 / 3 * BeadHeight * 2 * BeadHalfWidthPixels * Pixel * (BeadEnd - BeadStart - (BreakEnd - BreakStart)) * Pixel;
    /// <summary>销钉半径、长度、轴线倾斜角（绕 X 轴，度）。</summary>
    public const double PinRadius = 3, PinLength = 20, PinTiltDegrees = 4;
    /// <summary>大箱子长、宽、高（mm）与偏航角（度）。</summary>
    public const double BoxLength = 300, BoxWidth = 200, BoxHeight = 150, BoxYaw = 20;
}

public static partial class VisionCaseData
{
    private static void Ensure3DApps(string root)
    {
        var dir = Path.Combine(root, "3d");
        Directory.CreateDirectory(dir);
        HeightMapFile.Write(Path.Combine(dir, "spi.tif"), SolderPaste());
        var warp = Path.Combine(dir, "warp");
        Directory.CreateDirectory(warp);
        for (int i = 0; i < VisionCase3DTruth.Warps.Length; i++) HeightMapFile.Write(Path.Combine(warp, $"board_{i + 1:00}.tif"), WarpedBoard(VisionCase3DTruth.Warps[i], 30 + i));
        HeightMapFile.Write(Path.Combine(dir, "chips.tif"), Chips());
        HeightMapFile.Write(Path.Combine(dir, "bead.tif"), Bead());
        PointCloudFile.Write(Path.Combine(dir, "pin.ply"), Pin());
        PointCloudFile.Write(Path.Combine(dir, "boxes.ply"), Boxes());
    }

    /// <summary>以中心为基准、宽 <paramref name="size"/> 像素的整像素范围（[−size/2, size/2)，正好 size 个像素）。</summary>
    private static bool Inside(int offset, int size) => offset >= -size / 2 && offset < size - size / 2;

    private static double Noise(Random random, double sigma) => VisionCaseCanvas.Gaussian(random) * sigma;

    private static VisionHeightMap Map(int w, int h, int seed, Func<int, int, double> height, double noise)
    {
        var random = new Random(seed);
        var z = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                z[y * w + x] = (float)(height(x, y) + Noise(random, noise));
        return VisionHeightMap.FromHeights(w, h, z, VisionCase3DTruth.Pixel, VisionCase3DTruth.Pixel);
    }

    /// <summary>PCB 上 8 块锡膏（板面略倾斜）。</summary>
    private static VisionHeightMap SolderPaste() => Map(400, 300, 21, (x, y) =>
    {
        double v = 1 + .0002 * x + .0001 * y;
        var pads = VisionCase3DTruth.PasteCenters;
        for (int i = 0; i < pads.Length; i++)
        {
            if (i == 5) continue; // 漏印
            if (Inside(x - pads[i].X, VisionCase3DTruth.PasteWidth) && Inside(y - pads[i].Y, VisionCase3DTruth.PasteHeight))
                v += i == 2 ? VisionCase3DTruth.PasteThickness / 2 : VisionCase3DTruth.PasteThickness;
        }
        return v;
    }, .002);

    /// <summary>翘曲的板：中间低四周高的碗形 + 整体倾斜（放在传送带上不水平）。</summary>
    private static VisionHeightMap WarpedBoard(double warp, int seed) => Map(400, 300, seed, (x, y) =>
    {
        double u = (x - 200) / 200.0, v = (y - 150) / 150.0;
        return 2 + .0005 * x + warp * (u * u + v * v) / 2;
    }, .002);

    /// <summary>PCB 上 6 个片式元件：正常、缺件、正常、正常、一端翘起、错件。</summary>
    private static VisionHeightMap Chips() => Map(400, 300, 22, (x, y) =>
    {
        double v = 1 + .0001 * x;
        var chips = VisionCase3DTruth.ChipCenters;
        for (int i = 0; i < chips.Length; i++)
        {
            if (i == 1) continue; // 缺件
            double dx = x - chips[i].X, dy = y - chips[i].Y;
            if (!Inside(x - chips[i].X, VisionCase3DTruth.ChipWidth) || !Inside(y - chips[i].Y, VisionCase3DTruth.ChipHeight)) continue;
            v += i switch
            {
                4 => VisionCase3DTruth.ChipThickness + .4 * (dx / VisionCase3DTruth.ChipWidth + .5), // 一端翘起：0.8 → 1.2
                5 => .5,                                                                                // 错件（更薄）
                _ => VisionCase3DTruth.ChipThickness,
            };
        }
        return v;
    }, .003);

    /// <summary>一条直胶线（抛物线截面），中间断胶 1 mm。</summary>
    private static VisionHeightMap Bead() => Map(400, 200, 23, (x, y) =>
    {
        double v = 2 + .0003 * y;
        if (x >= VisionCase3DTruth.BeadStart && x < VisionCase3DTruth.BeadEnd && (x < VisionCase3DTruth.BreakStart || x >= VisionCase3DTruth.BreakEnd))
        {
            double d = (y - 100) / VisionCase3DTruth.BeadHalfWidthPixels;
            if (Math.Abs(d) < 1) v += VisionCase3DTruth.BeadHeight * (1 - d * d);
        }
        return v;
    }, .003);

    /// <summary>底板 + 一根倾斜 4° 的圆柱销钉（侧面和顶面）。</summary>
    private static VisionPointCloud Pin()
    {
        var random = new Random(24);
        var points = new List<Point3D>();
        double r = VisionCase3DTruth.PinRadius, tilt = VisionCase3DTruth.PinTiltDegrees * Math.PI / 180;
        double baseX = 2, baseY = -3;
        for (double x = -20; x <= 20; x += .5)
            for (double y = -20; y <= 20; y += .5)
                if ((x - baseX) * (x - baseX) + (y - baseY) * (y - baseY) > (r + .5) * (r + .5)) points.Add(new Point3D(x, y, Noise(random, .01)));
        // 圆柱局部坐标 (r cosθ, r sinθ, t) 绕 X 轴转 tilt：y' = y cos − z sin，z' = y sin + z cos。
        Point3D Local(double lx, double ly, double lz) =>
            new(baseX + lx, baseY + ly * Math.Cos(tilt) - lz * Math.Sin(tilt), ly * Math.Sin(tilt) + lz * Math.Cos(tilt));
        for (int i = 0; i < 6000; i++)
        {
            double t = random.NextDouble() * 2 * Math.PI, rr = r + Noise(random, .01);
            points.Add(Local(rr * Math.Cos(t), rr * Math.Sin(t), random.NextDouble() * VisionCase3DTruth.PinLength));
        }
        for (int i = 0; i < 400; i++)
        {
            double t = random.NextDouble() * 2 * Math.PI, rr = r * Math.Sqrt(random.NextDouble());
            points.Add(Local(rr * Math.Cos(t), rr * Math.Sin(t), VisionCase3DTruth.PinLength + Noise(random, .01)));
        }
        return VisionPointCloud.FromPoints(points);
    }

    /// <summary>地面上一个大箱子（转 20°）和一个小包裹，相机从上往下看：只看到顶面和地面。</summary>
    private static VisionPointCloud Boxes()
    {
        var random = new Random(25);
        var points = new List<Point3D>();
        double yaw = VisionCase3DTruth.BoxYaw * Math.PI / 180, c = Math.Cos(yaw), s = Math.Sin(yaw);
        const double bx = 20, by = -10, px = -220, py = 170, pl = 100, pw = 80, ph = 60;
        bool InBox(double x, double y)
        {
            double u = (x - bx) * c + (y - by) * s, v = -(x - bx) * s + (y - by) * c;
            return Math.Abs(u) * 2 <= VisionCase3DTruth.BoxLength && Math.Abs(v) * 2 <= VisionCase3DTruth.BoxWidth;
        }
        bool InParcel(double x, double y) => Math.Abs(x - px) * 2 <= pl && Math.Abs(y - py) * 2 <= pw;
        for (double x = -300; x <= 300; x += 4)
            for (double y = -250; y <= 250; y += 4)
                if (!InBox(x, y) && !InParcel(x, y)) points.Add(new Point3D(x, y, Noise(random, .5)));
        for (double u = -VisionCase3DTruth.BoxLength / 2; u <= VisionCase3DTruth.BoxLength / 2; u += 2)
            for (double v = -VisionCase3DTruth.BoxWidth / 2; v <= VisionCase3DTruth.BoxWidth / 2; v += 2)
                points.Add(new Point3D(bx + u * c - v * s, by + u * s + v * c, VisionCase3DTruth.BoxHeight + Noise(random, .5)));
        for (double x = -pl / 2; x <= pl / 2; x += 2)
            for (double y = -pw / 2; y <= pw / 2; y += 2)
                points.Add(new Point3D(px + x, py + y, ph + Noise(random, .5)));
        return VisionPointCloud.FromPoints(points);
    }
}
