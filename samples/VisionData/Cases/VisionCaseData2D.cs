using System.IO;
namespace DP.WorkFlow.Samples.Cases;

/// <summary>二维案例的已知真值（生成图像时用的参数），检查项拿它比对。</summary>
public static class VisionCaseTruth
{
    /// <summary>测量板：中心、宽高、角度°。</summary>
    public const double PlateX = 320, PlateY = 240, PlateWidth = 360, PlateHeight = 220, PlateAngle = 4;
    /// <summary>测量板上的大孔（板坐标）与半径。</summary>
    public const double HoleU = -95, HoleV = 0, HoleRadius = 45.5;
    /// <summary>测量板上的小孔（板坐标）与半径。</summary>
    public const double SmallHoleU = 100, SmallHoleV = -40, SmallHoleRadius = 22.25;
    /// <summary>测量板上的槽（板坐标中心、宽）。</summary>
    public const double SlotU = 100, SlotV = 55, SlotWidth = 24.6, SlotLength = 70;
    /// <summary>两圆相交图：圆 A、圆 B。</summary>
    public const double CircleAX = 260, CircleAY = 240, CircleAR = 90, CircleBX = 390, CircleBY = 250, CircleBR = 70;
    /// <summary>定位场景里零件的位姿：中心 X、Y、角度°（模板中心对应零件中心）。</summary>
    public static readonly (double X, double Y, double Angle)[] Poses = { (300, 230, 0), (350, 260, 12), (270, 210, -20) };
    /// <summary>模板图上零件中心。</summary>
    public const double TemplatePartX = 100, TemplatePartY = 90;
    /// <summary>像素当量（mm/像素），九点标定与对位用。</summary>
    public const double MillimetersPerPixel = .05;
    /// <summary>标定板：内角点列、行、格子像素、左上内角点、角度°、点间距 mm。</summary>
    public const int BoardColumns = 9, BoardRows = 6;
    /// <summary>标定板几何。</summary>
    public const double BoardSquare = 40, BoardX0 = 150, BoardY0 = 130, BoardAngle = 3, BoardPitch = 5;
    /// <summary>镜头：fx fy cx cy k1。</summary>
    public const double LensF = 600, LensK1 = -.25;
    /// <summary>条码内容（EAN-13，含校验位）。</summary>
    public const string Ean13 = "6901234567892";
    /// <summary>字符验证：期望文本。</summary>
    public const string Characters = "A1B2";

    /// <summary>测量板坐标（u 沿板长边，v 沿板短边）转图像坐标。</summary>
    public static (double X, double Y) Plate(double u, double v)
    {
        double a = PlateAngle * Math.PI / 180;
        return (PlateX + u * Math.Cos(a) - v * Math.Sin(a), PlateY + u * Math.Sin(a) + v * Math.Cos(a));
    }

    /// <summary>九点标定的“机械真值”：图像点 → 机械坐标（mm），X 同向、Y 反向，带 1.5° 安装偏角。</summary>
    public static (double X, double Y) Machine(double x, double y)
    {
        double a = 1.5 * Math.PI / 180, s = MillimetersPerPixel;
        double u = (x - 320) * s, v = -(y - 240) * s;
        return (100 + u * Math.Cos(a) - v * Math.Sin(a), 50 + u * Math.Sin(a) + v * Math.Cos(a));
    }

    /// <summary>九点标定的 Mark 图像位置。</summary>
    public static IReadOnlyList<(double X, double Y)> NinePoints { get; } =
        (from row in new[] { 140.3, 240.6, 340.2 } from col in new[] { 180.4, 320.7, 460.1 } select (col, row)).ToArray();

    /// <summary>标定板第 (列, 行) 个内角点的图像位置。</summary>
    public static (double X, double Y) BoardCorner(int column, int row)
    {
        double a = BoardAngle * Math.PI / 180, u = column * BoardSquare, v = row * BoardSquare;
        return (BoardX0 + u * Math.Cos(a) - v * Math.Sin(a), BoardY0 + u * Math.Sin(a) + v * Math.Cos(a));
    }
}

public static partial class VisionCaseData
{
    private const int W = 640, H = 480;

    private static void Ensure2D(string root)
    {
        string D(params string[] parts) => Path.Combine(new[] { root, "2d" }.Concat(parts).ToArray());

        // —— 采集与成像质量 ——
        var scene = Scene();
        scene.Copy().Noise(1, 1).Save(D("quality", "1_sharp.pgm"));
        scene.Copy().Blur(3.2).Noise(1, 2).Save(D("quality", "2_blur.pgm"));
        scene.Copy().Map((_, _, v) => v * .22).Noise(1, 3).Save(D("quality", "3_dark.pgm"));
        for (int i = 1; i <= 4; i++) scene.Copy().Noise(18, 10 + i).Save(D("average", $"frame_{i}.pgm"));

        // —— 预处理：彩色图 + 椒盐噪声 ——
        var color = new VisionCaseCanvas(W, H, 150, 150, 150);
        color.Circle(200, 240, 90, 40, 60, 160).Rect(450, 240, 160, 120, 0, 160, 60, 40);
        var salt = new Random(5);
        var pepper = color.Copy();
        for (int k = 0; k < 15000; k++)
        {
            int x = salt.Next(W), y = salt.Next(H); double value = salt.Next(2) * 255;
            pepper.Fill((px, py) => px >= x && px < x + 1 && py >= y && py < y + 1, value, value, value, (x, y, x + 1, y + 1));
        }
        pepper.Save(D("preprocess", "salt.ppm"));

        // —— 平场校正：暗角白场 + 暗场 + 同一光照下的工件 ——
        double Vignette(int x, int y) { double dx = (x - 320) / 400.0, dy = (y - 240) / 400.0; return 1 - .45 * (dx * dx + dy * dy); }
        new VisionCaseCanvas(W, H, 0).Map((x, y, _) => 12 + 225 * Vignette(x, y)).Noise(1, 21).Save(D("flat", "white.pgm"));
        new VisionCaseCanvas(W, H, 12).Noise(1, 22).Save(D("flat", "dark.pgm"));
        var reflect = new VisionCaseCanvas(W, H, .8);
        reflect.Fill((x, y) => Math.Abs(x - 320) < 120 && Math.Abs(y - 240) < 60, .3);
        new VisionCaseCanvas(W, H, 0).Map((x, y, _) => 12 + 225 * Vignette(x, y) * Sample(reflect, x, y)).Noise(1, 23).Save(D("flat", "part.pgm"));

        // —— 频带滤波：缓变背景 + 细划痕 ——
        var band = new VisionCaseCanvas(W, H, 0).Map((x, y, _) => 130 + 55 * Math.Sin(x / 90.0) + 35 * Math.Cos(y / 70.0));
        var scratch = new VisionCaseCanvas(W, H, 0).Line(120, 100, 300, 160, 2.5, 1).Line(380, 300, 520, 380, 2.5, 1);
        band.Map((x, y, v) => v - 28 * Sample(scratch, x, y)).Noise(2, 31).Save(D("band", "scratch.pgm"));

        // —— 图像差分：标准样 vs 待测（多一个缺陷点） ——
        var golden = Scene();
        golden.Copy().Noise(2, 41).Save(D("diff", "golden.pgm"));
        golden.Copy().Circle(500, 360, 7, 120).Noise(2, 42).Save(D("diff", "test.pgm"));

        // —— 极坐标展开：环上刻度 ——
        var ring = new VisionCaseCanvas(W, H, 30).Ring(320, 240, 80, 150, 190);
        for (int k = 0; k < 12; k++)
        {
            double a = k * 30 * Math.PI / 180;
            ring.Line(320 + 95 * Math.Cos(a), 240 + 95 * Math.Sin(a), 320 + 135 * Math.Cos(a), 240 + 135 * Math.Sin(a), k == 0 ? 10 : 4, 40);
        }
        ring.Noise(2, 51).Save(D("polar", "ring.pgm"));

        // —— Blob：多种形状 + 噪点 ——
        var blobs = new VisionCaseCanvas(W, H, 210)
            .Circle(120, 120, 34, 40).Circle(300, 120, 22, 40).Circle(470, 120, 11, 40)
            .Ring(150, 340, 20, 45, 40).Rect(430, 340, 120, 50, 30, 40);
        var dots = new Random(61);
        for (int k = 0; k < 40; k++) blobs.Circle(20 + dots.NextDouble() * 600, 20 + dots.NextDouble() * 440, 1.2, 60);
        blobs.Noise(4, 62).Save(D("blob", "parts.pgm"));
        var uneven = new VisionCaseCanvas(W, H, 0).Map((x, _, _) => 70 + 160.0 * x / W);
        foreach (var (x, y) in new[] { (80.0, 120.0), (240.0, 300.0), (330.0, 140.0), (450.0, 360.0), (560.0, 120.0), (600.0, 400.0) })
        {
            var spot = new VisionCaseCanvas(W, H, 0).Circle(x, y, 14, 1);
            uneven.Map((px, py, v) => v - 45 * Sample(spot, px, py));
        }
        uneven.Noise(3, 63).Save(D("blob", "uneven.pgm"));

        // —— 颜色 ——
        new VisionCaseCanvas(W, H, 128, 128, 128)
            .Circle(130, 140, 70, 205, 40, 45).Rect(320, 140, 130, 130, 0, 40, 175, 60).Circle(510, 140, 70, 40, 60, 205)
            .Circle(130, 350, 55, 150, 30, 35).Rect(330, 350, 140, 90, 15, 225, 205, 40)
            .Noise(3, 71).Save(D("color", "patches.ppm"));

        // —— 模板定位 ——
        Part(new VisionCaseCanvas(200, 180, 60), VisionCaseTruth.TemplatePartX, VisionCaseTruth.TemplatePartY, 0).Noise(2, 80).Save(D("template", "template.pgm"));
        for (int i = 0; i < VisionCaseTruth.Poses.Length; i++)
        {
            var (x, y, angle) = VisionCaseTruth.Poses[i];
            Part(new VisionCaseCanvas(W, H, 60), x, y, angle).Circle(90, 400, 25, 150).Noise(3, 81 + i).Save(D("pose", $"scene_{i + 1}.pgm"));
        }

        // —— 测量板 ——
        Plate().Noise(2.5, 91).Save(D("measure", "plate.pgm"));
        new VisionCaseCanvas(W, H, 215)
            .Circle(VisionCaseTruth.CircleAX, VisionCaseTruth.CircleAY, VisionCaseTruth.CircleAR, 50)
            .Circle(VisionCaseTruth.CircleBX, VisionCaseTruth.CircleBY, VisionCaseTruth.CircleBR, 50)
            .Noise(2.5, 92).Save(D("measure", "circles.pgm"));

        // —— 标定：棋盘格、九点 Mark、畸变网格 ——
        Board().Noise(2, 101).Save(D("calib", "board.pgm"));
        for (int i = 0; i < 9; i++)
        {
            var (x, y) = VisionCaseTruth.NinePoints[i];
            new VisionCaseCanvas(W, H, 200).Circle(x, y, 18, 30).Noise(2, 110 + i).Save(D("nine", $"mark_{i + 1}.pgm"));
        }
        new VisionCaseCanvas(80, 80, 200).Circle(40, 40, 18, 30).Save(D("nine-template", "mark.pgm"));
        Distorted().Noise(2, 120).Save(D("calib", "distorted.pgm"));

        // —— 差异模型：合格样（轻微噪声/亮度波动）+ 待测 ——
        var good = Scene();
        for (int i = 1; i <= 6; i++) good.Copy().Map((_, _, v) => v * (1 + (i - 3.5) * .006)).Noise(3, 130 + i).Save(D("variation", "train", $"good_{i}.pgm"));
        good.Copy().Noise(3, 140).Save(D("variation", "test", "1_ok.pgm"));
        good.Copy().Circle(470, 330, 6, 255).Line(160, 300, 210, 330, 2, 70).Noise(3, 141).Save(D("variation", "test", "2_defect.pgm"));

        // —— 识别：一维码、字符、模板分类 ——
        Barcode(VisionCaseTruth.Ean13).Save(D("barcode", "ean13.pgm"));
        var glyphs = Glyphs();
        foreach (var (ch, glyph) in glyphs) glyph.Save(D("ocv", "glyphs", ch + ".bmp"));
        Text("A1B2", glyphs).Noise(2, 150).Save(D("ocv", "text", "1_ok.bmp"));
        Text("A1B8", glyphs).Noise(2, 151).Save(D("ocv", "text", "2_wrong.bmp"));
        Face(true, 0).Noise(2, 160).Save(D("classify", "front.pgm"));
        Face(false, 0).Noise(2, 161).Save(D("classify", "back.pgm"));
        Face(true, 6).Noise(3, 162).Save(D("classify", "scenes", "1_front.pgm"));
        Face(false, -5).Noise(3, 163).Save(D("classify", "scenes", "2_back.pgm"));
    }

    private static double Sample(VisionCaseCanvas canvas, int x, int y) => canvas.Gray(x, y);

    /// <summary>通用场景：亮底上的几个深色零件（质量、多帧平均、差分、差异模型共用）。</summary>
    private static VisionCaseCanvas Scene() => new VisionCaseCanvas(W, H, 185)
        .Rect(200, 200, 180, 110, 0, 70).Circle(450, 180, 60, 55).Circle(450, 180, 22, 185)
        .Rect(330, 380, 260, 30, 0, 90).Line(80, 60, 560, 60, 3, 120);

    /// <summary>不对称零件（L 形 + 圆孔 + 缺角），中心 (cx, cy)，旋转 angle°。</summary>
    private static VisionCaseCanvas Part(VisionCaseCanvas canvas, double cx, double cy, double angle)
    {
        double a = angle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        (double, double) P(double u, double v) => (cx + u * c - v * s, cy + u * s + v * c);
        var (x1, y1) = P(0, 0); canvas.Rect(x1, y1, 120, 90, angle, 200);
        var (x2, y2) = P(-35, -20); canvas.Circle(x2, y2, 16, 60);
        var (x3, y3) = P(30, 25); canvas.Rect(x3, y3, 40, 20, angle, 60);
        var (x4, y4) = P(45, -32); canvas.Rect(x4, y4, 30, 26, angle, 60);
        return canvas;
    }

    /// <summary>测量板：亮板、两个孔、一条槽，深色背景。</summary>
    private static VisionCaseCanvas Plate()
    {
        var canvas = new VisionCaseCanvas(W, H, 45)
            .Rect(VisionCaseTruth.PlateX, VisionCaseTruth.PlateY, VisionCaseTruth.PlateWidth, VisionCaseTruth.PlateHeight, VisionCaseTruth.PlateAngle, 205);
        var (hx, hy) = VisionCaseTruth.Plate(VisionCaseTruth.HoleU, VisionCaseTruth.HoleV);
        var (sx, sy) = VisionCaseTruth.Plate(VisionCaseTruth.SmallHoleU, VisionCaseTruth.SmallHoleV);
        var (gx, gy) = VisionCaseTruth.Plate(VisionCaseTruth.SlotU, VisionCaseTruth.SlotV);
        return canvas.Circle(hx, hy, VisionCaseTruth.HoleRadius, 45).Circle(sx, sy, VisionCaseTruth.SmallHoleRadius, 45)
            .Rect(gx, gy, VisionCaseTruth.SlotWidth, VisionCaseTruth.SlotLength, VisionCaseTruth.PlateAngle, 45);
    }

    /// <summary>棋盘格：内角点 9×6，左上内角点在 (BoardX0, BoardY0)。</summary>
    private static VisionCaseCanvas Board()
    {
        double a = VisionCaseTruth.BoardAngle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a), q = VisionCaseTruth.BoardSquare;
        var canvas = new VisionCaseCanvas(W, H, 120);
        return canvas.Fill((x, y) =>
        {
            double dx = x - VisionCaseTruth.BoardX0, dy = y - VisionCaseTruth.BoardY0;
            double u = (dx * c + dy * s) / q + 1, v = (-dx * s + dy * c) / q + 1;
            if (u < 0 || v < 0 || u >= VisionCaseTruth.BoardColumns + 1 || v >= VisionCaseTruth.BoardRows + 1) return false;
            return ((int)Math.Floor(u) + (int)Math.Floor(v)) % 2 == 0;
        }, 20).Fill((x, y) =>
        {
            double dx = x - VisionCaseTruth.BoardX0, dy = y - VisionCaseTruth.BoardY0;
            double u = (dx * c + dy * s) / q + 1, v = (-dx * s + dy * c) / q + 1;
            if (u < 0 || v < 0 || u >= VisionCaseTruth.BoardColumns + 1 || v >= VisionCaseTruth.BoardRows + 1) return false;
            return ((int)Math.Floor(u) + (int)Math.Floor(v)) % 2 == 1;
        }, 235);
    }

    /// <summary>径向畸变（桶形）下拍到的直线网格。</summary>
    private static VisionCaseCanvas Distorted()
    {
        double f = VisionCaseTruth.LensF, k1 = VisionCaseTruth.LensK1, cx = W / 2.0, cy = H / 2.0;
        bool Ideal(double x, double y) =>
            Math.Abs(((x - 40) % 80 + 80) % 80 - 40) < 3 || Math.Abs(((y - 40) % 80 + 80) % 80 - 40) < 3;
        return new VisionCaseCanvas(W, H, 200).Fill((x, y) =>
        {
            // 畸变像点 → 理想像点：迭代求 r_u，使 r_d = r_u (1 + k1 r_u²)。
            double xd = (x - cx) / f, yd = (y - cy) / f, xu = xd, yu = yd;
            for (int k = 0; k < 8; k++) { double r2 = xu * xu + yu * yu; xu = xd / (1 + k1 * r2); yu = yd / (1 + k1 * r2); }
            return Ideal(cx + xu * f, cy + yu * f);
        }, 40);
    }

    /// <summary>EAN-13 条码图（模块 3 像素，含静区）。</summary>
    private static VisionCaseCanvas Barcode(string digits)
    {
        string[] l = { "0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011" };
        string[] g = l.Select(p => new string(p.Select(ch => ch == '0' ? '1' : '0').Reverse().ToArray())).ToArray();
        string[] r = l.Select(p => new string(p.Select(ch => ch == '0' ? '1' : '0').ToArray())).ToArray();
        string[] parity = { "LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL" };
        var bits = new System.Text.StringBuilder("101");
        string p = parity[digits[0] - '0'];
        for (int i = 1; i <= 6; i++) bits.Append(p[i - 1] == 'L' ? l[digits[i] - '0'] : g[digits[i] - '0']);
        bits.Append("01010");
        for (int i = 7; i <= 12; i++) bits.Append(r[digits[i] - '0']);
        bits.Append("101");
        const int module = 3, quiet = 15;
        var canvas = new VisionCaseCanvas((bits.Length + 2 * quiet) * module, 200, 235);
        for (int i = 0; i < bits.Length; i++)
            if (bits[i] == '1') { int x0 = (quiet + i) * module; canvas.Fill((x, y) => x >= x0 && x < x0 + module && y >= 30 && y < 170, 25, 25, 25, (x0, 30, x0 + module, 170)); }
        return canvas.Noise(3, 170);
    }

    private static readonly Dictionary<char, string[]> Font = new()
    {
        ['A'] = new[] { ".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#" },
        ['B'] = new[] { "####.", "#...#", "#...#", "####.", "#...#", "#...#", "####." },
        ['1'] = new[] { "..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###." },
        ['2'] = new[] { ".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####" },
        ['8'] = new[] { ".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###." },
    };

    private const int Cell = 6, GlyphW = 5 * Cell + 8, GlyphH = 7 * Cell + 8;

    private static void DrawGlyph(VisionCaseCanvas canvas, char ch, double x0, double y0)
    {
        var rows = Font[ch];
        for (int row = 0; row < 7; row++)
            for (int col = 0; col < 5; col++)
                if (rows[row][col] == '#')
                {
                    double x = x0 + col * Cell, y = y0 + row * Cell;
                    canvas.Fill((px, py) => px >= x && px < x + Cell && py >= y && py < y + Cell, 30, 30, 30, ((int)x, (int)y, (int)x + Cell + 1, (int)y + Cell + 1));
                }
    }

    private static Dictionary<char, VisionCaseCanvas> Glyphs() => Font.Keys.ToDictionary(ch => ch, ch =>
    {
        var canvas = new VisionCaseCanvas(GlyphW, GlyphH, 225);
        DrawGlyph(canvas, ch, 4, 4);
        return canvas;
    });

    private static VisionCaseCanvas Text(string text, Dictionary<char, VisionCaseCanvas> glyphs)
    {
        _ = glyphs;
        var canvas = new VisionCaseCanvas(320, 120, 225);
        for (int i = 0; i < text.Length; i++) DrawGlyph(canvas, text[i], 40 + i * (5 * Cell + 18), 39);
        return canvas;
    }

    /// <summary>正反面：正面有圆标记，反面有十字标记。</summary>
    private static VisionCaseCanvas Face(bool front, double angle)
    {
        var canvas = new VisionCaseCanvas(320, 240, 50).Rect(160, 120, 200, 140, angle, 200);
        double a = angle * Math.PI / 180;
        (double, double) P(double u, double v) => (160 + u * Math.Cos(a) - v * Math.Sin(a), 120 + u * Math.Sin(a) + v * Math.Cos(a));
        var (x, y) = P(-45, 0);
        if (front) canvas.Circle(x, y, 28, 50).Circle(x, y, 14, 200);
        else canvas.Rect(x, y, 60, 14, angle, 50).Rect(x, y, 14, 60, angle, 50);
        var (x2, y2) = P(55, -35);
        canvas.Rect(x2, y2, 40, 20, angle, 50);
        return canvas;
    }
}
