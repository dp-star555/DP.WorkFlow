using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>画面刷新：缩放、选中等只改显示的操作不重算有效掩膜；ROI 改了才重算。</summary>
public sealed class VisionFrameEditorRefreshTests
{
    [Fact]
    public async Task Zoom_ReusesEffectiveMask_RoiChangeRebuildsIt()
    {
        var node = new WorkflowNodeCatalog().RegisterImageNodes().Snapshot().Values.Select(d => d.Factory()).OfType<AnalyzeVisionFrameNodeModel>()
            .First(n => n.RangeCapability == EWorkflowVisionRange.Region && n is not FindVisionShapeNodeModel && !n.HasDedicatedRangeEditor);
        node.Regions.Add(new WorkflowVisionRoi { Id = "a", Shape = EWorkflowVisionRoiShape.Rectangle, CenterX = 20, CenterY = 10, Width = 10, Height = 6 });
        using var page = new VisionFrameEditorPageModel(node, reader: new Reader(), enableTemplateEditing: false);
        await page.LoadImageFileAsync("a.png");

        CanvasLayer Mask()
        {
            using var frame = page.Capture(0);
            Assert.NotNull(frame);
            return Assert.Single(frame!.Overlay!.Layers, l => l.Id == "effective-mask");
        }

        var first = Mask();
        page.ImagePixelsPerScreenPixel = 3;
        Assert.Same(first, Mask());
        page.SetDisplay(VisionDisplayToggles.LabelsId, false);
        Assert.Same(first, Mask());

        node.Regions[0].Width = 20;
        page.InvalidatePreview();
        var changed = Mask();
        Assert.NotSame(first, changed);
        Assert.Equal(20 * 6, ((RegionGeometry)Assert.Single(changed.Visuals).Geometry).AreaPixels);
    }

    private sealed class Reader : IImageFileReader
    {
        public Task<IImageSource> ReadAsync(string path, CancellationToken token = default)
            => Task.FromResult<IImageSource>(VisionImage.CopyFrom(new ImageInfo(64, 32, EPixelLayout.Gray8), new byte[64 * 32]));
    }
}
