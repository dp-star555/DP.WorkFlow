using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>对位计算节点：输入经标定映射后交给中立对位计算，θ方向、各轴位移、距离差检查。</summary>
public sealed class VisionAlignmentNodeTests
{
    // 图像 Y 向下、机械 Y 向上，0.05 mm/像素；旋转中心 (12, 30)。
    private static AffineCalibration Calibration(bool withCenter = true) => CalibrationSolver.SolveAffine(new[]
    {
        new CalibrationSample(new Coordinate2D(0, 0), new Coordinate2D(0, 50)),
        new CalibrationSample(new Coordinate2D(100, 0), new Coordinate2D(5, 50)),
        new CalibrationSample(new Coordinate2D(0, 100), new Coordinate2D(0, 45))
    }, withCenter ? Enumerable.Range(0, 5).Select(i => new Coordinate2D(12 + 8 * Math.Cos(i * .3), 30 + 8 * Math.Sin(i * .3))).ToArray() : null);

    private static WorkflowInput<double> V(double value) => WorkflowInput<double>.FromLiteral(value);

    private static ComputeVisionAlignmentNodeModel Node(EVisionAlignmentMode mode) => new()
    {
        Id = "align", Mode = mode, Calibration = WorkflowInput<AffineCalibration>.FromBinding(new WorkflowBindingKey("solve", "$")),
        X1 = V(220), Y1 = V(310), Angle = V(4), X2 = V(820), Y2 = V(330),
        TargetX1 = V(200), TargetY1 = V(300), TargetAngle = V(1.5), TargetX2 = V(800), TargetY2 = V(300)
    };

    private static async Task<VisionAlignmentResult> Run(ComputeVisionAlignmentNodeModel node, AffineCalibration calibration)
    {
        var result = await new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new ComputeVisionAlignmentNodeHandler()), new WorkflowContext(new WorkflowServiceProvider()))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Calibration] = calibration });
        Assert.True(result.Success, result.Message);
        return Assert.IsType<VisionAlignmentResult>(result.Output);
    }

    [Fact]
    public async Task PointAngle_MapsThroughCalibrationAndAppliesAngleDirection()
    {
        var calibration = Calibration();
        var node = Node(EVisionAlignmentMode.PointAngle);
        Assert.Empty(node.ValidateConfiguration());
        var expected = AlignmentSolver.Solve(
            AlignmentSolver.MapPose(calibration.Transform, new Coordinate2D(220, 310), 4),
            AlignmentSolver.MapPose(calibration.Transform, new Coordinate2D(200, 300), 1.5), calibration.RotationCenter!.Value);
        var result = await Run(node, calibration);
        Assert.Equal(expected.DeltaX, result.DeltaX, 9); Assert.Equal(expected.DeltaY, result.DeltaY, 9);
        // 机械 Y 向上，图像中顺时针多转 2.5° 的产品在机械坐标中要正向（+X→+Y）转回 2.5°。
        Assert.Equal(2.5, result.DeltaAngle, 9);
        node.ReverseAngle = true;
        Assert.Equal(-2.5, (await Run(node, calibration)).DeltaAngle, 9);
        Assert.Empty(result.AxisMoves); Assert.Equal(0, result.Axis1);
    }

    [Fact]
    public async Task TwoPoints_ReportsSpanAxisMovesAndChecksLimit()
    {
        var calibration = Calibration();
        var node = Node(EVisionAlignmentMode.TwoPoints);
        node.Axes = new() { new() { Name = "U", X = 12, Y = 0, DirectionDegrees = 0 }, new() { Name = "V", X = 40, Y = 30, DirectionDegrees = 90 }, new() { Name = "W", X = -16, Y = 30, DirectionDegrees = 90 } };
        var result = await Run(node, calibration);
        var c = AlignmentSolver.Solve(calibration.Transform(new(220, 310)), calibration.Transform(new(820, 330)), calibration.Transform(new(200, 300)), calibration.Transform(new(800, 300)), calibration.RotationCenter!.Value);
        Assert.Equal(c.SpanDifference, result.SpanDifference, 9);
        Assert.True(result.SpanDifference > 0);
        Assert.Equal(3, result.AxisMoves.Count);
        Assert.Equal(AlignmentSolver.AxisMoves(c, calibration.RotationCenter!.Value, new[] { new AlignmentAxis(new(40, 30), 90) })[0], result.Axis2, 9);
        node.MaximumSpanDifference = 1e-6;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, calibration));
    }

    [Fact]
    public async Task MissingRotationCenter_AndUnboundCalibration_AreRejected()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Node(EVisionAlignmentMode.PointAngle), Calibration(withCenter: false)));
        Assert.Contains("旋转中心", error.Message);
        Assert.Contains("必须绑定标定结果（需含旋转中心）。", new ComputeVisionAlignmentNodeModel().ValidateConfiguration());
    }
}
