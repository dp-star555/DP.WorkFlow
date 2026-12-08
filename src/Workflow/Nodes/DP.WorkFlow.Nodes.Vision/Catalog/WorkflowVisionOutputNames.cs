using DP.Vision;
using DP.Vision.Algorithms;
using DP.Vision.Tools;

namespace DP.WorkFlow;

/// <summary>为 DP.Vision 输出类型登记中文成员名称；这些类型位于外部程序集，无法直接标注显示特性。</summary>
public static class WorkflowVisionOutputNames
{
    private static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["FrameId"] = "图像标识",
        ["SourceId"] = "相机标识",
        ["TemplateFrameId"] = "模板标识",
        ["Image"] = "图像",
        ["Status"] = "完成状态",
        ["Summary"] = "摘要",
        ["DisplayGeometry"] = "显示图形",
        ["DisplayItems"] = "显示项",
        ["Geometry"] = "几何",
        ["Marker"] = "标记点",
        ["Role"] = "显示角色",
        ["Label"] = "图上标签",
        ["Detail"] = "点击说明",
        ["CoordinateSystem"] = "坐标系",
        ["Found"] = "是否找到",
        ["Score"] = "匹配分数",
        ["CenterX"] = "中心X",
        ["CenterY"] = "中心Y",
        ["AngleDegrees"] = "角度(°)",
        ["Scale"] = "缩放",
        ["ReferenceX"] = "参考点X",
        ["ReferenceY"] = "参考点Y",
        ["ReferenceAngleDegrees"] = "参考方向(°)",
        ["Transform"] = "姿态变换",
        ["Reference"] = "模板参考",
        ["CenterPoint"] = "匹配中心",
        ["ReferencePoint"] = "参考点",
        ["ReferenceToImage"] = "参考坐标映射",
        ["MatchGeometry"] = "匹配轮廓",
        ["ModelContours"] = "模型轮廓(模板坐标)",
        ["ModelGeometry"] = "模型轮廓",
        ["Bounds"] = "外接矩形",
        ["Count"] = "数量",
        ["Contours"] = "轮廓列表",
        ["TotalLength"] = "总长度",
        ["Matches"] = "全部匹配",
        ["Index"] = "序号",
        ["Blobs"] = "Blob 列表",
        ["MeasuredCentroids"] = "质心",
        ["LocatedCentroids"] = "质心(双坐标)",
        ["Width"] = "宽度",
        ["Height"] = "高度",
        ["Region"] = "区域",
        ["Area"] = "面积",
        ["Model"] = "测量模型",
        ["A"] = "端点 A",
        ["B"] = "端点 B",
        ["MeasuredA"] = "端点 A(带来源)",
        ["MeasuredB"] = "端点 B(带来源)",
        ["MeasuredLine"] = "拟合直线",
        ["LocatedA"] = "端点 A(双坐标)",
        ["LocatedB"] = "端点 B(双坐标)",
        ["Radius"] = "半径",
        ["LocalRadius"] = "局部半径",
        ["RmsError"] = "均方根误差",
        ["LocalRmsError"] = "局部均方根误差",
        ["PointCount"] = "边缘点数",
        ["InlierIndices"] = "内点索引",
        ["InlierCount"] = "内点数",
        ["Start"] = "采样起点",
        ["End"] = "采样终点",
        ["LocatedStart"] = "采样起点(双坐标)",
        ["LocatedEnd"] = "采样终点(双坐标)",
        ["SampleStep"] = "采样步长",
        ["Profile"] = "灰度剖面",
        ["Edges"] = "边缘",
        ["Shape"] = "卡尺形状",
        ["EdgeMode"] = "边缘模式",
        ["Pairs"] = "边缘对",
        ["PairCount"] = "边缘对数",
        ["Widths"] = "各边缘对宽度",
        ["MeanWidth"] = "平均宽度",
        ["MinimumWidth"] = "最小宽度",
        ["MaximumWidth"] = "最大宽度",
        ["MeasuredPairCenters"] = "边缘对中点",
        ["First"] = "第一个边缘",
        ["Second"] = "第二个边缘",
        ["Midpoint"] = "中点",
        ["Center"] = "圆心",
        ["StartAngleDegrees"] = "起始角(°)",
        ["SweepDegrees"] = "扫描角度(°)",
        ["Path"] = "扫描路径",
        ["Line"] = "直线卡尺原始结果",
        ["Gradient"] = "梯度",
        ["Position"] = "位置",
        ["MeasuredEdges"] = "边缘点",
        ["LocatedEdges"] = "边缘点(双坐标)",
        ["PixelCount"] = "像素数",
        ["Red"] = "红色均值",
        ["Green"] = "绿色均值",
        ["Blue"] = "蓝色均值",
        ["M11"] = "M11(X←X)",
        ["M12"] = "M12(X←Y)",
        ["Tx"] = "X 平移",
        ["M21"] = "M21(Y←X)",
        ["M22"] = "M22(Y←Y)",
        ["Ty"] = "Y 平移",
        ["RotationCenter"] = "旋转中心",
        ["X"] = "X",
        ["Y"] = "Y",
        ["ImagePosition"] = "原图坐标",
        ["LocalPosition"] = "局部坐标",
        ["ImageLength"] = "原图长度",
        ["Space"] = "坐标空间",
        ["First"] = "首个",
        ["Centroid"] = "质心",
        ["Features"] = "形状特征",
        ["Circularity"] = "圆度",
        ["Elongation"] = "轴比",
        ["GridPerimeter"] = "栅格周长",
        ["MajorAxisLength"] = "长轴长度",
        ["MinorAxisLength"] = "短轴长度",
        ["OrientationRadians"] = "方向(弧度)",
        ["Fit"] = "拟合结果",
        ["EdgePoints"] = "边缘点",
        ["CaliperCount"] = "卡尺数量",
        ["FoundCount"] = "找到边缘数",
        ["Inliers"] = "是否计算点",
        ["InlierPoints"] = "计算点",
        ["OutlierPoints"] = "忽略点",
        ["OutlierCount"] = "忽略点数",
        ["CaliperScans"] = "各卡尺位置",
        ["HalfBand"] = "单侧带宽",
        ["EdgePairs"] = "边缘对",
        ["MeasuredCenter"] = "圆心(带来源)",
        ["RectangleCenter"] = "矩形中心(带来源)",
        ["Items"] = "测量项",
        ["AllFound"] = "全部找到",
        ["FailedCount"] = "失败项数",
        ["FailedNames"] = "失败项",
        ["Error"] = "失败原因",
        ["Value"] = "测量结果",
        ["ResultRows"] = "逐项结果",
        ["Sides"] = "各边",
        ["SideLines"] = "各边直线",
        ["Corners"] = "角点",
        ["LocalWidth"] = "局部宽度",
        ["LocalHeight"] = "局部高度",
        ["MaximumCornerError"] = "最大直角偏差(°)",
        ["LocatedCenter"] = "圆心(双坐标)",
        ["Diameter"] = "直径",
        ["Mode"] = "距离模式",
        ["Kind"] = "测量对象",
        ["Distance"] = "距离",
        ["Unit"] = "单位",
        ["UnitName"] = "单位名称",
        ["CalibrationRms"] = "标定误差",
        ["Id"] = "标识",
        ["Name"] = "名称",
        ["Version"] = "版本",
        ["Signature"] = "语义签名",
        ["Verdict"] = "判定结论",
        ["Passed"] = "是否合格",
        ["Reason"] = "原因",
        ["Reasons"] = "原因列表",
        ["Grades"] = "等级统计",
        ["Defects"] = "缺陷列表",
        ["Code"] = "类别",
        ["Grade"] = "等级",
        ["AreaPixels"] = "面积",
        ["Length"] = "长度",
        ["MeanGray"] = "平均灰度",
        ["Contrast"] = "对比度",
        ["TotalArea"] = "总面积",
        ["MaximumArea"] = "最大面积",
        ["AllowedCount"] = "允许个数",
        ["AllowedTotalArea"] = "允许总面积",
        ["Exceeded"] = "是否超限"
    };

    // 同名成员在缺陷类型里含义不同：分数是来源给出的异常分数，不是匹配分数。
    private static readonly IReadOnlyDictionary<string, string> DefectNames = new Dictionary<string, string>(Names.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal)
    {
        ["Score"] = "异常分数",
        ["Center"] = "中心"
    };

    private static readonly IReadOnlyDictionary<string, string> GradeNames = new Dictionary<string, string>(Names.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal)
    {
        ["Status"] = "状态", ["ReasonCode"] = "原因", ["Symbol"] = "码", ["OverallGrade"] = "等级分", ["OverallLetter"] = "等级",
        ["Parameters"] = "参数", ["ScanCount"] = "扫描线数", ["Id"] = "参数Id", ["Name"] = "名称", ["Value"] = "实测值", ["Grade"] = "等级分", ["Letter"] = "等级"
    };

    private static readonly IReadOnlyDictionary<string, string> ClassNames = new Dictionary<string, string>(Names.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal)
    {
        ["Status"] = "状态", ["ReasonCode"] = "原因", ["Label"] = "类别", ["Score"] = "分数", ["Margin"] = "领先分差",
        ["Classes"] = "各类别", ["Match"] = "匹配", ["Found"] = "达标", ["Best"] = "最佳匹配", ["DisplayGeometry"] = "显示几何"
    };

    private static readonly IReadOnlyDictionary<string, string> ColorNames = new Dictionary<string, string>(Names.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal)
    {
        ["Status"] = "状态", ["ReasonCode"] = "原因", ["Label"] = "颜色", ["DeltaE"] = "色差", ["Metric"] = "色差公式", ["MaximumDeltaE"] = "最大色差",
        ["Measured"] = "RGB均值", ["Lab"] = "Lab色值", ["Hsv"] = "HSV色值", ["Candidates"] = "各参考色差", ["Name"] = "参考名称",
        ["L"] = "L*", ["A"] = "a*", ["B"] = "b*", ["Hue"] = "色相(°)", ["Saturation"] = "饱和度", ["Value"] = "明度"
    };

    private static readonly IReadOnlyDictionary<string, string> QualityNames = new Dictionary<string, string>(Names.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal)
    {
        ["Passed"] = "合格", ["Reasons"] = "不合格原因", ["PixelCount"] = "像素数", ["Mean"] = "平均灰度", ["StandardDeviation"] = "灰度标准差",
        ["Minimum"] = "最小灰度", ["Maximum"] = "最大灰度", ["BrightFraction"] = "过曝比例", ["DarkFraction"] = "欠曝比例", ["Sharpness"] = "清晰度",
        ["LaplacianVariance"] = "拉普拉斯方差", ["Tenengrad"] = "Tenengrad值"
    };

    private static readonly IReadOnlyDictionary<string, string> DeepNames = new Dictionary<string, string>(Names.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal)
    {
        ["Status"] = "状态", ["ReasonCode"] = "原因", ["Label"] = "类别", ["Score"] = "分数", ["MinimumScore"] = "最低分数", ["Classes"] = "各类别",
        ["Detections"] = "目标", ["Count"] = "目标数", ["X"] = "左上X", ["Y"] = "左上Y", ["Center"] = "中心", ["Box"] = "目标框", ["Angle"] = "框方向(弧度)",
        ["Segments"] = "各类别区域", ["Area"] = "面积(像素)"
    };

    private static readonly IReadOnlyDictionary<string, string> CalibrationNames = new Dictionary<string, string>(Names.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal)
    {
        ["Plane"] = "平面映射", ["Model"] = "映射模型", ["WorldName"] = "世界坐标", ["Unit"] = "单位", ["CameraId"] = "相机",
        ["ImageWidth"] = "图像宽", ["ImageHeight"] = "图像高", ["Lens"] = "镜头参数", ["MaxError"] = "最大误差", ["IsAffine"] = "可作坐标系",
        ["Matrix"] = "矩阵", ["Residuals"] = "逐点残差", ["SampleCount"] = "点数"
    };

    private static readonly Lazy<bool> Registered = new(() =>
    {
        foreach (var type in new[] { typeof(VisionCalibration), typeof(PlaneCalibration) })
            WorkflowOutputDisplayNames.Register(type, CalibrationNames);
        foreach (var type in new[] { typeof(DeepClassificationResult), typeof(DeepClassScore), typeof(DeepDetectionResult), typeof(DeepDetection), typeof(DeepSegmentationResult), typeof(DeepSegment) })
            WorkflowOutputDisplayNames.Register(type, DeepNames);
        foreach (var type in new[] { typeof(ImageQualityResult), typeof(SharpnessResult) })
            WorkflowOutputDisplayNames.Register(type, QualityNames);
        foreach (var type in new[] { typeof(ColorJudgeResult), typeof(ColorCandidate), typeof(LabColor), typeof(HsvColor) })
            WorkflowOutputDisplayNames.Register(type, ColorNames);
        foreach (var type in new[] { typeof(LinearBarcodeGradeResult), typeof(BarcodeGradeParameter) })
            WorkflowOutputDisplayNames.Register(type, GradeNames);
        foreach (var type in new[] { typeof(TemplateClassificationResult), typeof(TemplateClassScore) })
            WorkflowOutputDisplayNames.Register(type, ClassNames);
        foreach (var type in new[]
        {
            typeof(ImageFrame), typeof(BlobAnalysisResult), typeof(BlobObservation), typeof(BlobShapeFeatures), typeof(ColorAnalysisResult),
            typeof(TemplatePoseResult), typeof(TemplatePoseMatch), typeof(AffineCalibration), typeof(Coordinate2D),
            typeof(RegionAnalysisResult), typeof(CaliperResult), typeof(VisionCaliperMeasurement), typeof(VisionCaliperEdge), typeof(VisionCaliperEdgePair), typeof(VisionFindLineResult), typeof(VisionFindCircleResult), typeof(VisionFindRectangleResult), typeof(VisionMeasureGroupResult), typeof(VisionMeasureItemResult), typeof(VisionCaliperScan), typeof(VisionFoundEdgePair), typeof(RobustCircleResult), typeof(RobustLineResult), typeof(VisionPoint), typeof(VisionLine),
            typeof(GeometricDistanceResult), typeof(VisionCoordinateSystemResult), typeof(VisionCoordinateDefinition), typeof(VisionDisplayItem), typeof(ContourExtractionResult)
        })
            WorkflowOutputDisplayNames.Register(type, Names);
        foreach (var type in new[] { typeof(VisionDefect), typeof(VisionDefectSet), typeof(VisionDefectJudgement), typeof(VisionDefectGradeSummary) })
            WorkflowOutputDisplayNames.Register(type, DefectNames);
        return true;
    });

    /// <summary>登记名称表；重复调用无副作用。</summary>
    public static void EnsureRegistered() => _ = Registered.Value;
}
