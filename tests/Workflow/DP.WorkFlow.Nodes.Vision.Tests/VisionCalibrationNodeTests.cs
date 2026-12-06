using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow.Tests;

/// <summary>图像去畸变节点：两种参数来源、标定缓存、标定失败的判定。</summary>
public sealed class VisionCalibrationNodeTests
{
    private const string Text = "40 20 50 50 20 10 -0.1 0.01 0 0 0";

    private static ImageFrame Frame()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), new byte[800]);
        return new ImageFrame("source", image);
    }

    private static WorkflowInput<ImageFrame> Bound() => WorkflowInput<ImageFrame>.FromBinding(new WorkflowBindingKey("file", "$"));

    private static Task<NodeExecutionResult> Run(UndistortVisionImageNodeModel node, WorkflowServiceProvider services, ImageFrame frame) =>
        new WorkflowNodeTrialRunner(new WorkflowNodeHandlerCatalog().Register(new UndistortVisionImageNodeHandler()), new WorkflowContext(services))
            .RunAsync(node, new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [node.Frame] = frame });

    [Fact]
    public async Task Parameters_PassCameraScaleAndBorder_AndOutputNewFrame()
    {
        using var frame = Frame();
        using var scope = new WorkflowVisionFrameScope();
        var undistorter = new RecordingUndistorter();
        var node = new UndistortVisionImageNodeModel { Id = "u", Frame = Bound(), CameraParameters = Text, Scale = .8, Border = 7, Interpolation = EImageInterpolation.Nearest };
        Assert.Empty(node.ValidateConfiguration());
        Assert.Equal("algorithm", Assert.Single(node.GetAlgorithmSlots()).Name);
        var services = new WorkflowServiceProvider().Add<IImageUndistorter>(undistorter).Add<IWorkflowVisionFrameScope>(scope);
        var result = await Run(node, services, frame);
        Assert.True(result.Success, result.Message);
        Assert.Equal(CameraIntrinsicsText.Parse(Text).Key, undistorter.Cameras.Single().Key);
        Assert.Equal((.8, (byte)7, EImageInterpolation.Nearest), (undistorter.Scale, undistorter.Border, undistorter.Interpolation));
        Assert.NotEqual("source", Assert.IsType<ImageFrame>(result.Output).FrameId);
        Assert.Contains(new UndistortVisionImageNodeModel { CameraParameters = "1 2 3" }.ValidateConfiguration(), e => e.StartsWith("相机参数无效", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CalibrationImages_CalibrateOnceSkippingMissingBoards_AndRecalibrateWhenFilesChange()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dp-calib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var name in new[] { "a.png", "b.png", "c.png", "none.png", "d.png" }) File.WriteAllBytes(Path.Combine(folder, name), new byte[] { 1 });
            using var frame = Frame();
            using var scope = new WorkflowVisionFrameScope();
            var reader = new CountingReader(); var detector = new FakeDetector(); var calibrator = new FakeCalibrator(); var undistorter = new RecordingUndistorter();
            var node = new UndistortVisionImageNodeModel
            {
                Id = "u", Frame = Bound(), Source = EVisionCameraSource.CalibrationImages, CalibrationFolder = folder, Columns = 3, Rows = 3, Pitch = 1, Distortion = ECameraDistortion.RadialTangential
            };
            Assert.Empty(node.ValidateConfiguration());
            Assert.Equal(new[] { "algorithm", "detector", "calibrator", "reader" }, node.GetAlgorithmSlots().Select(s => s.Name));
            var services = new WorkflowServiceProvider().Add<IImageUndistorter>(undistorter).Add<ICalibrationTargetDetector>(detector)
                .Add<ICameraCalibrator>(calibrator).Add<IImageFileReader>(reader).Add<IWorkflowVisionFrameScope>(scope);
            for (int run = 0; run < 2; run++) Assert.True((await Run(node, services, frame)).Success);
            Assert.Equal(5, reader.Count);
            Assert.Equal(4, calibrator.Views);
            Assert.Equal(ECameraDistortion.RadialTangential, calibrator.Distortion);
            Assert.Equal(FakeCalibrator.Camera.Key, undistorter.Cameras[1].Key);
            File.Delete(Path.Combine(folder, "d.png"));
            Assert.True((await Run(node, services, frame)).Success);
            Assert.Equal(9, reader.Count);
            Assert.Equal(3, calibrator.Views);
            File.Delete(Path.Combine(folder, "c.png"));
            var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, services, frame));
            Assert.Contains("只有 2 张标定图找到了完整的标定板", failed.Message);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task CalibrationImages_RejectsErrorAboveLimit()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dp-calib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var name in new[] { "a.png", "b.png", "c.png" }) File.WriteAllBytes(Path.Combine(folder, name), new byte[] { 1 });
            using var frame = Frame();
            using var scope = new WorkflowVisionFrameScope();
            var node = new UndistortVisionImageNodeModel
            {
                Id = "u", Frame = Bound(), Source = EVisionCameraSource.CalibrationImages, CalibrationFolder = folder, Columns = 3, Rows = 3, Pitch = 1, MaximumRmsError = .05
            };
            var services = new WorkflowServiceProvider().Add<IImageUndistorter>(new RecordingUndistorter()).Add<ICalibrationTargetDetector>(new FakeDetector())
                .Add<ICameraCalibrator>(new FakeCalibrator { Offset = 1 }).Add<IImageFileReader>(new CountingReader()).Add<IWorkflowVisionFrameScope>(scope);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(node, services, frame));
            Assert.Contains("超过上限", error.Message);
            Assert.Contains("误差上限必须为0.01..10。", new UndistortVisionImageNodeModel { Source = EVisionCameraSource.CalibrationImages, CalibrationFolder = folder, MaximumRmsError = 0 }.ValidateConfiguration());
        }
        finally { Directory.Delete(folder, true); }
    }

    private sealed class RecordingUndistorter : IImageUndistorter
    {
        public List<CameraIntrinsics> Cameras { get; } = new();
        public double Scale { get; private set; }
        public byte Border { get; private set; }
        public EImageInterpolation Interpolation { get; private set; }
        public IImageSource Undistort(IImageSource image, CameraIntrinsics camera, double scale = 1, EImageInterpolation interpolation = EImageInterpolation.Bilinear, byte border = 0, CancellationToken token = default)
        {
            Cameras.Add(camera); Scale = scale; Border = border; Interpolation = interpolation;
            return VisionImage.CopyFrom(image.Info, new byte[image.Info.ByteLength]);
        }
    }

    private sealed class CountingReader : IImageFileReader
    {
        public int Count { get; private set; }
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default)
        {
            Count++;
            // 用第一个字节记下文件名，供检测器分辨“找不到标定板”的图。
            byte tag = Path.GetFileName(path) == "none.png" ? (byte)0 : (byte)Path.GetFileName(path)[0];
            var pixels = new byte[800]; pixels[0] = tag;
            return Task.FromResult(VisionImage.CopyFrom(new ImageInfo(40, 20, EPixelLayout.Gray8), pixels));
        }
    }

    /// <summary>按理想相机投影出精确点；“none”图返回 null。</summary>
    private sealed class FakeDetector : ICalibrationTargetDetector
    {
        public CalibrationTargetObservation? Detect(IImageSource image, CalibrationTargetSpec spec, CancellationToken token = default)
        {
            var row = new byte[1]; image.CopyTo(0, row, 0, 1);
            if (row[0] == 0) return null;
            var pose = FakeCalibrator.Pose(row[0]);
            return new CalibrationTargetObservation(spec, Enumerable.Range(0, spec.Count).Select(i =>
            {
                var o = spec.ObjectPoint(i);
                return FakeCalibrator.Camera.Project(pose.Normalized(o.X, o.Y));
            }).ToArray());
        }
    }

    private sealed class FakeCalibrator : ICameraCalibrator
    {
        public static readonly CameraIntrinsics Camera = new(40, 20, 50, 50, 20, 10);
        public static CameraPose Pose(int tag) => new(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, -1 + tag % 3 * .1, -1, 20);
        public double Offset { get; init; }
        public int Views { get; private set; }
        public ECameraDistortion Distortion { get; private set; }
        public CameraCalibration Calibrate(IReadOnlyList<CalibrationTargetObservation> views, int width, int height, ECameraDistortion distortion = ECameraDistortion.Radial, CancellationToken token = default)
        {
            Views = views.Count; Distortion = distortion;
            var camera = new CameraIntrinsics(width, height, Camera.Fx, Camera.Fy, Camera.Cx + Offset, Camera.Cy);
            var poses = views.Select(v => new CameraPose(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, (v.ImagePoints[0].X - Camera.Cx) / Camera.Fx * 20, -1, 20)).ToArray();
            return CameraCalibration.Create(camera, poses, views);
        }
    }
}
