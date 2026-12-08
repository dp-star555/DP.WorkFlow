using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>通用图像页只读节点声明和编辑器注册表，不按节点类型判断。</summary>
public sealed class VisionEditorDeclarationTests
{
    private static VisionCoordinateSystem System() => new(new VisionCoordinateDefinition("work", "工件"), "frame", 400, 400,
        CoordinateMatrix2D.FromAffine(0, -2, 100, 2, 0, 50));

    private static List<WorkflowVisionRoi> Same(IEnumerable<WorkflowVisionRoi> regions) => regions.ToList();

    [Fact]
    public void Registry_CreatesBuiltInGizmos_AndLaterRegistrationWins()
    {
        Assert.IsType<VisionCaliperGizmo>(VisionCanvasGizmos.Create(new MeasureVisionCaliperNodeModel()));
        Assert.IsType<VisionFindShapeGizmo>(VisionCanvasGizmos.Create(new FindVisionCircleNodeModel()));
        Assert.Null(VisionCanvasGizmos.Create(new CreateVisionRegionNodeModel()));

        var custom = new FindVisionRectangleNodeModel();
        IVisionCanvasGizmo? created = null;
        VisionCanvasGizmos.Register(node => ReferenceEquals(node, custom) ? created = new VisionFindShapeGizmo(custom) : null);
        var gizmo = VisionCanvasGizmos.Create(custom);
        Assert.Same(created, gizmo);
        Assert.IsType<VisionFindShapeGizmo>(VisionCanvasGizmos.Create(new FindVisionRectangleNodeModel()));
    }

    [Fact]
    public void Gizmos_DeclareTheirLayouts()
    {
        var caliper = new VisionCaliperGizmo(new MeasureVisionCaliperNodeModel());
        Assert.Equal(new[] { EVisionCaliperLayout.Line, EVisionCaliperLayout.Annulus }, caliper.Layouts.Select(l => l.Layout));
        Assert.True(caliper.CanSwitchLayout);
        Assert.Equal(EVisionCaliperLayout.Line, caliper.Layout!.Layout);

        var circle = new VisionFindShapeGizmo(new FindVisionCircleNodeModel());
        Assert.False(circle.CanSwitchLayout);
        Assert.Equal(EVisionCaliperLayout.Annulus, Assert.Single(circle.Layouts).Layout);
        Assert.False(circle.SetLayout(EVisionCaliperLayout.Line));
        Assert.Equal(EVisionCaliperLayout.Rectangle, new VisionFindShapeGizmo(new FindVisionRectangleNodeModel()).Layout!.Layout);
        Assert.Equal(EVisionCaliperLayout.Line, new VisionFindShapeGizmo(new FindVisionLineNodeModel()).Layout!.Layout);
    }

    [Fact]
    public void Nodes_DeclareEditingTraits()
    {
        var circle = new FindVisionCircleNodeModel();
        Assert.True(circle.HasDedicatedRangeEditor);
        Assert.True(circle.KeepsCircularRegions);
        Assert.NotNull(circle.NoImageHint);
        Assert.False(new FindVisionLineNodeModel().KeepsCircularRegions);
        Assert.True(new CreateVisionRegionNodeModel().AlwaysShowsEffectiveMask);
        Assert.False(new CreateVisionRegionNodeModel().HasDedicatedRangeEditor);
        Assert.True(new MeasureVisionGroupNodeModel().UsesLocalDistances);
        Assert.False(new CreateVisionRegionNodeModel().UsesLocalDistances);
    }

    [Fact]
    public void LineCaliper_RemapsEndpointsAndDistances_AndRoundTrips()
    {
        var system = System();
        var node = new MeasureVisionCaliperNodeModel { StartX = 100, StartY = 50, EndX = 100, EndY = 90, HalfWidth = 2, MinimumSeparation = 4, BandSampleStep = 1 };
        var write = node.PrepareCoordinateRemap(new VisionLocalRemap(null, system, node.UsesLocalDistances, Same));
        Assert.Equal(100, node.StartX); // 校验阶段不写入
        write!.Invoke();
        Assert.Equal(0, node.StartX, 9); Assert.Equal(0, node.StartY, 9);
        Assert.Equal(20, node.EndX, 9); Assert.Equal(0, node.EndY, 9);
        Assert.Equal(2, node.MinimumSeparation, 9);

        node.PrepareCoordinateRemap(new VisionLocalRemap(system, null, true, Same))!.Invoke();
        Assert.Equal(100, node.StartX, 9); Assert.Equal(90, node.EndY, 9); Assert.Equal(4, node.MinimumSeparation, 9);
    }

    [Fact]
    public void ArcCaliperAndFindCircle_RotateStartAngle()
    {
        var system = System();
        var arc = new MeasureVisionCaliperNodeModel { Shape = EVisionCaliperShape.Arc, CenterX = 100, CenterY = 50, Radius = 20, StartAngle = 0, SweepAngle = 90, HalfWidth = 2, BandSampleStep = 1 };
        arc.PrepareCoordinateRemap(new VisionLocalRemap(null, system, true, Same))!.Invoke();
        Assert.Equal(10, arc.Radius, 9); Assert.Equal(-90, arc.StartAngle, 9);
        Assert.Equal(0, arc.CenterX, 9); Assert.Equal(0, arc.CenterY, 9);

        var circle = new FindVisionCircleNodeModel { SearchLength = 20, StartAngle = 30, BandSampleStep = 2 };
        circle.PrepareCoordinateRemap(new VisionLocalRemap(null, system, true, Same))!.Invoke();
        Assert.Equal(10, circle.SearchLength, 9); Assert.Equal(-60, circle.StartAngle, 9); Assert.Equal(1, circle.BandSampleStep, 9);
    }

    [Fact]
    public void InvalidCaliper_FailsBeforeWriting()
    {
        var node = new MeasureVisionCaliperNodeModel { StartX = 10, StartY = 10, EndX = 10, EndY = 10, HalfWidth = 2, MinimumSeparation = 4, BandSampleStep = 1 };
        Assert.ThrowsAny<ArgumentException>(() => node.PrepareCoordinateRemap(new VisionLocalRemap(null, System(), true, Same)));
        Assert.Equal(4, node.MinimumSeparation);
    }

    [Fact]
    public void MeasureGroup_RemapsItemRegionsAndFitsPlaceholders()
    {
        var group = new MeasureVisionGroupNodeModel();
        group.Items.Add(VisionMeasureItem.Create(EVisionMeasureKind.Circle, "圆1"));
        var shape = group.Items[0].Shape!;
        Assert.True(group.FitPlaceholderRange(640, 480));
        Assert.False(group.FitPlaceholderRange(640, 480));
        var length = ((FindVisionCircleNodeModel)shape).SearchLength;
        int mapped = 0;
        group.PrepareCoordinateRemap(new VisionLocalRemap(null, System(), true, r => { mapped++; return r.ToList(); }))!.Invoke();
        Assert.Equal(1, mapped);
        Assert.Equal(length / 2, ((FindVisionCircleNodeModel)shape).SearchLength, 9);
    }
}
