using System.IO;
namespace DP.WorkFlow.Samples.Cases;

/// <summary>全部验证案例，按组排列。</summary>
public static partial class VisionCaseLibrary
{
    /// <summary>全部案例。</summary>
    public static IReadOnlyList<VisionCase> All { get; } = Create();

    private static IReadOnlyList<VisionCase> Create() => ImageCases().Concat(RegionCases()).Concat(MeasureCases()).Concat(GeometryCases()).Concat(CalibrationCases()).Concat(InspectCases()).Concat(ThreeDCases()).Concat(ThreeDApplicationCases()).ToList();
}
