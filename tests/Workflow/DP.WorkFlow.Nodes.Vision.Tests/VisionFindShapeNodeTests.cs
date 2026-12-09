using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

public sealed class VisionFindShapeNodeTests
{
    [Fact]
    public void FindLine_CaliperScansFollowSearchBox()
    {
        var node = new FindVisionLineNodeModel
        {
            CaliperCount = 4, HalfWidth = 2, BandSampleStep = 1,
            Regions = new() { new() { Id = "box", CenterX = 50, CenterY = 50, Width = 80, Height = 20, Angle = 0 } }
        };
        var scans = node.CaliperScans();
        Assert.Equal(4, scans.Count);
        // 沿框宽度（X）均匀排布，每把沿高度方向（Y，从上到下）扫描。
        Assert.Equal(new[] { 20d, 40, 60, 80 }, scans.Select(s => Math.Round(s.Start.X, 6)));
        Assert.All(scans, s => Assert.Equal((40d, 60d, 2d), (Math.Round(s.Start.Y, 6), Math.Round(s.End.Y, 6), s.HalfBand)));
        node.ReverseScan = true;
        Assert.All(node.CaliperScans(), s => Assert.Equal(60, s.Start.Y, 6));
        node.EdgeMode = EVisionCaliperEdgeMode.Pair; node.MinimumPairWidth = 5; node.MaximumPairWidth = 2;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("边缘对宽度", StringComparison.Ordinal));
    }

    [Fact]
    public void FindCircle_SectorCalipers_FindDiskEdge()
    {
        // 暗圆盘（半径 40，圆心 (100,100)）在亮背景上：由内向外扫描，暗→亮边缘在半径 40 处。
        var pixels = new byte[200 * 200];
        for (var y = 0; y < 200; y++)
            for (var x = 0; x < 200; x++) pixels[y * 200 + x] = (x + .5 - 100) * (x + .5 - 100) + (y + .5 - 100) * (y + .5 - 100) <= 1600 ? (byte)20 : (byte)220;
        using var image = VisionImage.CopyFrom(new ImageInfo(200, 200, EPixelLayout.Gray8), pixels);
        using var frame = new ImageFrame("disk", image);
        var node = new FindVisionCircleNodeModel
        {
            CaliperCount = 8, SearchLength = 20, HalfWidth = 6, BandSampleStep = 1,
            Regions = new() { new() { Id = "search", Shape = EWorkflowVisionRoiShape.Ellipse, CenterX = 100, CenterY = 100, Width = 80, Height = 80 } }
        };
        var scans = node.CaliperScans();
        Assert.All(scans, s => Assert.Equal(new PointD(100, 100), s.ArcCenter));
        foreach (var scan in scans)
        {
            var edge = Assert.Single(VisionSectorCaliper.Measure(frame, scan, node.HalfWidth, 1, 20, ECaliperPolarity.Rising, 2));
            Assert.InRange(Math.Sqrt(Math.Pow(edge.Position.X - 100, 2) + Math.Pow(edge.Position.Y - 100, 2)), 39.3, 40.7);
            Assert.InRange(edge.Distance, 9.3, 10.7);
        }
    }

    [Fact]
    public void NewFindNodes_HavePlaceholderSearchRoi_FittedToFirstImage()
    {
        var line = new FindVisionLineNodeModel();
        var circle = new FindVisionCircleNodeModel();
        // 新建即可通过搜索范围校验（只剩输入图像未绑定这类与范围无关的提示）。
        Assert.DoesNotContain(line.ValidateConfiguration(), e => e.Contains("搜索框", StringComparison.Ordinal));
        Assert.DoesNotContain(circle.ValidateConfiguration(), e => e.Contains("期望圆", StringComparison.Ordinal) || e.Contains("搜索长度", StringComparison.Ordinal));
        Assert.Equal(10, line.CaliperScans().Count);

        Assert.True(line.FitPlaceholderSearchRoi(2544, 1608));
        var box = Assert.Single(line.Regions);
        Assert.Equal((1272d, 804d, 1272d, 322d), (box.CenterX, box.CenterY, box.Width, box.Height));
        Assert.False(line.FitPlaceholderSearchRoi(100, 100));   // 已不是占位值，不再改。

        Assert.True(circle.FitPlaceholderSearchRoi(1000, 800));
        Assert.Equal((500d, 400d, 320d, 320d), (circle.Regions[0].CenterX, circle.Regions[0].CenterY, circle.Regions[0].Width, circle.Regions[0].Height));

        var edited = new FindVisionLineNodeModel();
        edited.Regions[0].CenterX = 10;                          // 用户已移动过搜索框。
        Assert.False(edited.FitPlaceholderSearchRoi(2544, 1608));
    }

    [Fact]
    public void CaliperNode_ValidatesShapeSpecificParameters()
    {
        var node = new MeasureVisionCaliperNodeModel { Shape = EVisionCaliperShape.Arc, CenterX = 50, CenterY = 50, Radius = 30, StartAngle = 0, SweepAngle = 90 };
        Assert.DoesNotContain(node.ValidateConfiguration(), e => e.Contains("圆弧", StringComparison.Ordinal));
        node.SweepAngle = 0;
        Assert.Contains(node.ValidateConfiguration(), e => e.Contains("圆弧", StringComparison.Ordinal));
    }
}
