using System.IO;
using DP.Vision;
using DP.Vision.Algorithms;
using static DP.WorkFlow.Samples.Cases.VisionCaseBuilder;
using static DP.WorkFlow.Samples.Cases.VisionCaseCheck;

namespace DP.WorkFlow.Samples.Cases;

public static partial class VisionCaseLibrary
{
    private const string GroupRegion = "2D 区域、Blob 与颜色";

    private static IEnumerable<VisionCase> RegionCases()
    {
        yield return new VisionCase("2D-08", GroupRegion, "阈值 + 形态学 + Blob 筛选",
            "亮底上 5 个深色零件（含一个环）和 40 个噪点：阈值、开运算去噪点、填孔，再按面积筛掉小零件，剩 4 个。",
            """
            【场景】最常见的“数个数、量大小、找位置”：零件计数、孔/颗粒检测、缺料检测。

            【流程】读图 → 阈值分割（0..120 选暗区）→ 区域形态学（开运算，椭圆核半径 2：去掉小噪点）→ 区域形态学（填孔：环变成实心）→ 连通域分析（以区域为掩码）→ Blob 筛选（面积 ≥ 600，按面积降序）。

            【原理】阈值把像素分成前景/背景；开运算 = 先腐蚀后膨胀，比核小的斑点被删掉，大物体形状基本不变；闭运算相反，用于连接断裂、填小缝；填孔把被前景包围的背景补成前景。连通域分析把相连的前景像素分组，给出面积、质心、外接框、圆度、伸长度等特征。

            【看什么】阈值后区域里有很多噪点；开运算后噪点消失；填孔后环的面积变大（变成实心圆）；连通域 5 个，筛选后 4 个（最小的圆面积约 380 被筛掉），排第一的是填孔后的环（约 6362）。

            【参数】半径要大于噪点、小于要保留的最细结构的一半。筛选条件可组合面积、圆度（1 为正圆）、伸长度，用于区分“圆孔”和“划痕”。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "blob", "parts.pgm"), "读图");
                var threshold = b.Analyze<ThresholdVisionRegionNodeModel>("Vision.ThresholdRegion", "region", "阈值分割", "img");
                threshold.MinimumGray = 0; threshold.MaximumGray = 120;
                var open = b.Analyze<MorphVisionRegionNodeModel>("Vision.MorphRegion", "open", "开运算去噪点", "img");
                open.InputRegion = b.From<RegionAnalysisResult>("region"); open.Operation = ERegionMorphology.Open; open.Kernel = ERegionKernel.Ellipse; open.Radius = 2;
                var fill = b.Analyze<MorphVisionRegionNodeModel>("Vision.MorphRegion", "fill", "填孔", "img");
                fill.InputRegion = b.From<RegionAnalysisResult>("open"); fill.Operation = ERegionMorphology.FillHoles;
                b.NewRow();
                var blobs = b.Analyze<AnalyzeVisionBlobsNodeModel>("Vision.AnalyzeBlobs", "blobs", "连通域", "img");
                blobs.Mask = b.From<RegionAnalysisResult>("fill"); blobs.MinimumGray = 0; blobs.MaximumGray = 255;
                var select = b.Analyze<SelectVisionBlobsNodeModel>("Vision.SelectBlobs", "select", "按面积筛选", "img");
                select.Blobs = b.From<BlobAnalysisResult>("blobs"); select.MinimumArea = 600; select.SortKey = EBlobSortKey.Area; select.Descending = true;
            },
            new[]
            {
                new VisionCaseCheck("开运算去掉噪点：开运算后面积 < 阈值后面积", r =>
                    new(r.Number("open", "Area") < r.Number("region", "Area"), $"{r.Number("region", "Area"):F0} → {r.Number("open", "Area"):F0}")),
                new VisionCaseCheck("填孔后面积增加 ≥ 1200（环内孔 π·20² ≈ 1257）", r =>
                {
                    double gain = r.Number("fill", "Area") - r.Number("open", "Area");
                    return new(gain >= 1200, gain.ToString("F0"));
                }),
                Equal("blobs", "Count", 5, "连通域个数"),
                Equal("select", "Count", 4, "筛选后个数"),
                Range("select", "Blobs[0].Area", 6200, 6500, "排第一的是填孔后的环（π·45² ≈ 6362）"),
            });

        yield return new VisionCase("2D-09", GroupRegion, "光照不均：自动阈值与动态阈值",
            "背景从左到右由暗变亮，6 个暗斑只比局部背景暗 45；固定/自动阈值会把左侧背景选进来，动态阈值只选出 6 个斑。",
            """
            【场景】光照不均、产品表面有渐变时找局部暗点/亮点（脏污、气泡、凹坑）。

            【流程】读图 → 阈值（自动 Otsu，选暗侧）→ 阈值（动态：与 31×31 邻域均值比较，暗于均值 20 以上）→ 连通域（最小面积 50）。

            【原理】Otsu 在整幅直方图上找使两类方差最大的分界，适合双峰直方图；背景渐变时直方图不是双峰，分界会落在背景里。动态阈值把每个像素与它周围的平均值比，只看局部对比，所以不受缓慢的明暗变化影响。

            【看什么】自动阈值区域面积很大（左侧背景被选中）；动态阈值找到 6 个斑。

            【参数】动态半径要大于缺陷尺寸（本例斑直径 28，半径 15 → 窗口 31），偏移是最小局部对比度。极性：暗、亮或两者。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "blob", "uneven.pgm"), "读图");
                var auto = b.Analyze<ThresholdVisionRegionNodeModel>("Vision.ThresholdRegion", "auto", "自动阈值", "img");
                auto.Mode = EVisionThresholdMode.Auto; auto.AutoMethod = EAutoThresholdMethod.Otsu; auto.AutoSelect = EVisionAutoThresholdSelect.Dark;
                var dynamic = b.Analyze<ThresholdVisionRegionNodeModel>("Vision.ThresholdRegion", "dynamic", "动态阈值", "img");
                dynamic.Mode = EVisionThresholdMode.Dynamic; dynamic.DynamicRadius = 15; dynamic.DynamicOffset = 20; dynamic.DynamicPolarity = EDynamicThresholdPolarity.Dark;
                var blobs = b.Analyze<AnalyzeVisionBlobsNodeModel>("Vision.AnalyzeBlobs", "blobs", "暗斑", "img");
                blobs.Mask = b.From<RegionAnalysisResult>("dynamic"); blobs.MinimumGray = 0; blobs.MaximumGray = 255; blobs.MinimumArea = 50;
            },
            new[]
            {
                Range("auto", "Area", 20000, 400000, "自动阈值面积（背景被选进来）"),
                Equal("blobs", "Count", 6, "动态阈值找到的暗斑"),
            });

        yield return new VisionCase("2D-10", GroupRegion, "画区域、区域运算与区域灰度统计",
            "手画检测区（矩形减去一个圆），与阈值区域求交，只统计检测区内的零件灰度。",
            """
            【场景】只在零件的某一部分做检测，或者要把已知的结构（孔、标签、螺钉）排除掉。

            【流程】读图 → 创建区域（包含矩形 + 排除圆）→ 阈值（暗区）→ 区域运算（交集：检测区 ∩ 暗区）→ 灰度统计（掩码 = 交集区域）。

            【原理】ROI 规则：有效区域 = 所有“包含”的并集减去所有“排除”的并集，排除优先。区域运算支持并、交、差、对称差、补，输入输出都是像素精确的区域。灰度统计、连通域、颜色分析等节点都可以接“掩码”，只算掩码内的像素。

            【看什么】创建区域的面积 = 矩形面积 − 圆面积；交集只剩检测区里的零件部分；灰度统计的像素数等于交集面积，均值接近零件灰度 70。

            【注意】区域随坐标系随动（见 2D-12）；画笔掩码不随动。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "average", "frame_1.pgm"), "读图");
                var create = b.Analyze<CreateVisionRegionNodeModel>("Vision.CreateRegion", "roi", "检测区", "img");
                create.Regions = new() { Rect("检测区", 230, 230, 300, 200), Ellipse("避开标记", 200, 200, 60, 60) };
                create.Regions[1].Exclude = true;
                var threshold = b.Analyze<ThresholdVisionRegionNodeModel>("Vision.ThresholdRegion", "dark", "暗区", "img");
                threshold.MinimumGray = 0; threshold.MaximumGray = 120;
                var and = b.Analyze<RegionVisionSetOperationNodeModel>("Vision.RegionSetOperation", "and", "交集", "img");
                and.RegionA = b.From<RegionAnalysisResult>("roi"); and.RegionB = b.From<RegionAnalysisResult>("dark"); and.Operation = EVisionRegionSetOperation.Intersection;
                var stats = b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "stats", "区域灰度", "img");
                stats.Mask = b.From<RegionAnalysisResult>("and");
            },
            new[]
            {
                Range("roi", "Area", 57000, 57300, "检测区面积（60000 − π·30² ≈ 57173）"),
                new VisionCaseCheck("灰度统计像素数 = 交集面积", r =>
                    new(Math.Abs(r.Number("stats", "PixelCount") - r.Number("and", "Area")) < 1, $"{r.Number("stats", "PixelCount"):F0} / {r.Number("and", "Area"):F0}")),
                Range("stats", "Mean", 60, 80, "交集内平均灰度（零件 70）"),
            });

        yield return new VisionCase("2D-11", GroupRegion, "颜色提取、颜色统计与判色",
            "红、绿、蓝、深红、黄五块色块：HSV 提取红色（亮红和深红两块）；统计红色区域平均颜色；按参考色判定是“红”；饱和度通道单独输出。",
            """
            【场景】线缆颜色、指示灯、彩色标签、装配防错（零件颜色是否正确）。

            【流程】读彩色图 → 颜色提取（色相 340~20°、饱和度 ≥ 100、亮度 ≥ 60）→ 颜色分析（掩码 = 红色区域）→ 颜色判定（参考色 红/绿/蓝，ΔE ≤ 15，范围 = 左上红块）→ 颜色通道（饱和度）→ 灰度统计（饱和度图的灰底）。

            【原理】HSV 把颜色分为色相（是什么颜色）、饱和度（多纯）、亮度（多亮），比 RGB 更容易按“颜色”选；红色跨 0°，色相最小值大于最大值表示跨零。判色在 Lab 空间算色差 ΔE（CIEDE2000 最接近人眼感受），找最接近的参考色，并检查色差是否在允许范围内。

            【看什么】红色区域只含亮红和深红两块（黄、绿、蓝不在范围内）；红色区域平均 RGB 偏红；判色结果“红”且 OK；饱和度图上色块亮、灰底黑。

            【注意】颜色提取得到的区域属于彩色原图这一帧，只能给同一帧上的节点做掩码；要在灰度派生图上做连通域，应在派生图上重新分割。

            【参数】参考色用“名称=R,G,B”，多个用分号分隔；可以从实际图上取色。ΔE ≈ 2 人眼刚好可分辨，产线一般 5~15。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "color", "patches.ppm"), "读彩色图");
                var extract = b.Analyze<ExtractVisionColorNodeModel>("Vision.ExtractColor", "red", "提取红色", "img");
                extract.HueMinimum = 340; extract.HueMaximum = 20; extract.SaturationMinimum = 100; extract.ValueMinimum = 60;
                var color = b.Analyze<AnalyzeVisionColorNodeModel>("Vision.AnalyzeColor", "color", "红色区域颜色", "img");
                color.Mask = b.From<RegionAnalysisResult>("red");
                var judge = b.Analyze<JudgeVisionColorNodeModel>("Vision.JudgeColor", "judge", "判色", "img");
                judge.Regions = new() { Ellipse("色块", 130, 140, 80, 80) };
                judge.References = "红=205,40,45；绿=40,175,60；蓝=40,60,205"; judge.MaximumDeltaE = 15;
                b.NewRow();
                b.Analyze<ColorChannelVisionNodeModel>("Vision.ColorChannel", "saturation", "饱和度通道", "img").Channel = EColorChannel.Saturation;
                var stats = b.Analyze<GrayVisionStatisticsNodeModel>("Vision.GrayStatistics", "satStats", "灰底饱和度", "saturation");
                stats.Regions = new() { Rect("灰底", 560, 420, 60, 60) };
            },
            new[]
            {
                Range("red", "Area", 24000, 25800, "红色区域面积 ≈ 两块红色之和（π·70² + π·55² ≈ 24897）"),
                Equal("judge", "Label", "红", "判色结果"),
                Range("judge", "DeltaE", 0, 15, "色差 ΔE"),
                Range("satStats", "Mean", 0, 15, "灰底饱和度（接近 0）"),
            });
    }
}
