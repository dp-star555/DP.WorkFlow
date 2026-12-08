using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using DP.Vision;
using DP.Vision.Algorithms;

namespace DP.WorkFlow;

/// <summary>存图条件。</summary>
public enum EVisionImageSaveCondition
{
    /// <summary>每次都存。</summary>
    [Description("全部")] Always = 0,
    /// <summary>判定结果为 OK 时存。</summary>
    [Description("仅OK")] OnlyOk = 1,
    /// <summary>判定结果为 NG 时存。</summary>
    [Description("仅NG")] OnlyNg = 2
}

/// <summary>图像存储结果。</summary>
public sealed class WorkflowVisionImageSaveResult
{
    /// <summary>是否已写出或已交给后台写出。</summary>
    [DisplayName("已保存")] public bool Saved { get; init; }
    /// <summary>目标完整路径；未保存时为空字符串。</summary>
    [DisplayName("文件路径")] public string Path { get; init; } = string.Empty;
    /// <summary>未保存的原因（条件不满足、磁盘空间不足）；已保存时为空字符串。</summary>
    [DisplayName("未保存原因")] public string SkipReason { get; init; } = string.Empty;
    /// <summary>是否由后台写出。</summary>
    [DisplayName("后台保存")] public bool Background { get; init; }
    /// <summary>同步保存写出的字节数；后台保存或未保存时为 0。</summary>
    [DisplayName("文件字节数")] public long Bytes { get; init; }
    /// <summary>本节点后台队列中尚未写完的张数（含本张）。</summary>
    [DisplayName("后台待写张数")] public int Pending { get; init; }
}

/// <summary>
/// 图像存储：把输入图像按“目录 + 文件名模板”保存，可按 OK/NG 条件存、按磁盘剩余空间保护。
/// 默认后台保存：节点只登记一张图像租约就返回，5MP PNG 编码约 0.15~0.3 秒不拖慢节拍；
/// 后台队列满时节点等待（不丢图）；后台写失败在本节点下一次执行时报错，走失败端口。
/// 文件名模板占位符：{date} 年月日、{time} 时分秒、{ms} 毫秒、{seq} 本节点序号、{result} OK/NG、{node} 节点标题、{frame} 图像标识；“/”分子目录。
/// </summary>
[WorkflowNode("Vision.SaveImage", DisplayName = "图像存储", Category = WorkflowVisionCategories.Acquisition, OutputType = typeof(WorkflowVisionImageSaveResult), Icon = "save")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class SaveVisionImageNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator, IWorkflowVisionAlgorithmNode
{
    /// <summary>默认文件名模板。</summary>
    public const string DefaultPattern = "{date}/{result}/{time}_{ms}_{seq}";

    /// <inheritdoc/>
    public override string NodeType => "Vision.SaveImage";
    /// <summary>实现选择。</summary>
    [Browsable(false)]
    public VisionAlgorithmSelection Algorithm { get; set; } = new() { ImplementationId = "opencv.image-write" };
    /// <inheritdoc/>
    public IReadOnlyList<WorkflowVisionAlgorithmSlot> GetAlgorithmSlots() => new[] { new WorkflowVisionAlgorithmSlot("algorithm", typeof(IImageFileWriter), Algorithm) };

    /// <summary>输入图像。</summary>
    [WorkflowProperty("输入图像", "要保存的图像（原图或处理后的图）。", Category = "输入")]
    public WorkflowInput<ImageFrame> Frame { get; set; } = WorkflowInput<ImageFrame>.FromLiteral(null);
    /// <summary>判定结果。</summary>
    [WorkflowProperty("判定结果", "true 为 OK、false 为 NG；用于 {result} 占位符和按条件存图。", Category = "输入")]
    public WorkflowInput<bool> Passed { get; set; } = WorkflowInput<bool>.FromLiteral(true);
    /// <summary>保存目录。</summary>
    [WorkflowProperty("保存目录", "完整路径，不存在时自动创建，例如 D:\\Images。", Category = "保存")]
    public string Folder { get; set; } = string.Empty;
    /// <summary>文件名模板。</summary>
    [WorkflowProperty("文件名模板", "不含扩展名。占位符 {date} {time} {ms} {seq} {result} {node} {frame}，“/”表示子目录。", Category = "保存")]
    public string FileNamePattern { get; set; } = DefaultPattern;
    /// <summary>存图条件。</summary>
    [WorkflowProperty("存图条件", "全部、仅OK或仅NG；后两者要求绑定判定结果。", Category = "保存")]
    public EVisionImageSaveCondition Condition { get; set; }
    /// <summary>格式。</summary>
    [WorkflowProperty("图像格式", "BMP 最快文件最大；PNG/TIFF 无损；JPEG 最小但有损，不适合复检测量。", Category = "格式")]
    public EImageFileFormat Format { get; set; } = EImageFileFormat.Png;
    /// <summary>JPEG 质量。</summary>
    [WorkflowProperty("JPEG质量", "1..100。", Category = "格式", Advanced = true)]
    [WorkflowPropertyVisibleWhen(nameof(Format), nameof(EImageFileFormat.Jpeg))]
    public int JpegQuality { get; set; } = 95;
    /// <summary>PNG 压缩级别。</summary>
    [WorkflowProperty("PNG压缩级别", "0..9；0 最快不压缩，1 适合在线存图，9 最小最慢。", Category = "格式", Advanced = true)]
    [WorkflowPropertyVisibleWhen(nameof(Format), nameof(EImageFileFormat.Png))]
    public int PngCompression { get; set; } = 1;
    /// <summary>后台保存。</summary>
    [WorkflowProperty("后台保存", "开启时节点不等待编码和写盘；队列满时等待，不丢图。", Category = "性能", Advanced = true)]
    public bool Background { get; set; } = true;
    /// <summary>后台队列容量。</summary>
    [WorkflowProperty("后台队列容量", "1..256 张；每张占用一份图像内存。", Category = "性能", Advanced = true)]
    [WorkflowPropertyVisibleWhen(nameof(Background), "True")]
    public int QueueCapacity { get; set; } = 16;
    /// <summary>最小剩余空间。</summary>
    [WorkflowProperty("最小剩余空间(MB)", "目标磁盘剩余空间低于它时不保存（输出未保存原因，不报错）；0 表示不检查。", Category = "保护", Advanced = true)]
    public int MinimumFreeMegabytes { get; set; } = 1024;

    /// <summary>写选项。</summary>
    public ImageWriteOptions Options() => new(Format, JpegQuality, PngCompression, overwrite: false);

    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (Frame is not { Source: WorkflowValueSource.Binding, Binding: not null }) errors.Add("输入图像必须为绑定。");
        if (string.IsNullOrWhiteSpace(Folder) || !System.IO.Path.IsPathRooted(Folder)) errors.Add("保存目录必须是完整路径。");
        if (string.IsNullOrWhiteSpace(FileNamePattern)) errors.Add("文件名模板不能为空。");
        else if (VisionImageFileNames.Segments(FileNamePattern).Any(s => s is "." or "..")) errors.Add("文件名模板不能包含 . 或 .. 目录。");
        if (!Polyfill.IsDefined(Format) || !Polyfill.IsDefined(Condition)) errors.Add("格式或存图条件无效。");
        if (JpegQuality < 1 || JpegQuality > 100) errors.Add("JPEG质量必须在1..100。");
        if (PngCompression < 0 || PngCompression > 9) errors.Add("PNG压缩级别必须在0..9。");
        if (QueueCapacity < 1 || QueueCapacity > 256) errors.Add("后台队列容量必须在1..256。");
        if (MinimumFreeMegabytes < 0) errors.Add("最小剩余空间不能为负。");
        if (Condition != EVisionImageSaveCondition.Always && Passed is not { Source: WorkflowValueSource.Binding, Binding: not null })
            errors.Add("按OK/NG存图时判定结果必须为绑定。");
        return errors;
    }
}

/// <summary>文件名模板展开。</summary>
public static class VisionImageFileNames
{
    private static readonly char[] Invalid = System.IO.Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '|', '?', '*' }).Distinct().ToArray();

    /// <summary>按“/”或“\”拆分模板。</summary>
    /// <param name="pattern">模板。</param>
    public static IEnumerable<string> Segments(string pattern) => pattern.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim());

    /// <summary>展开模板为相对路径（不含扩展名）；占位符值中的非法文件名字符替换为“_”。</summary>
    /// <param name="pattern">模板。</param><param name="now">本地时间。</param><param name="sequence">序号。</param>
    /// <param name="passed">判定。</param><param name="node">节点标题。</param><param name="frameId">图像标识。</param>
    public static string Expand(string pattern, DateTime now, long sequence, bool passed, string node, string frameId)
    {
        string Clean(string value) => new string(value.Select(c => Invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray());
        string Segment(string segment) => Clean(segment
            .Replace("{date}", now.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
            .Replace("{time}", now.ToString("HHmmss", CultureInfo.InvariantCulture))
            .Replace("{ms}", now.ToString("fff", CultureInfo.InvariantCulture))
            .Replace("{seq}", sequence.ToString("D6", CultureInfo.InvariantCulture))
            .Replace("{result}", passed ? "OK" : "NG")
            .Replace("{node}", Clean(node))
            .Replace("{frame}", Clean(frameId)));
        var parts = Segments(pattern).Select(Segment).Where(s => s.Length > 0).ToArray();
        if (parts.Length == 0 || parts.Any(p => p is "." or "..")) throw new ArgumentException("文件名模板展开后无效。");
        return string.Join(System.IO.Path.DirectorySeparatorChar.ToString(), parts);
    }
}

/// <summary>
/// 进程内后台存图队列：有界、单写线程、按登记顺序写。图像以独立租约入队，写完释放。
/// 写入实现必须无状态（<see cref="IImageFileWriter"/> 的 OpenCV/HALCON 实现都是）。失败按节点记录，由该节点下一次执行取走并报错。
/// </summary>
public sealed class WorkflowVisionImageSaveQueue : IDisposable
{
    private sealed record Job(string NodeId, ImageFrame Frame, string Path, ImageWriteOptions Options, IImageFileWriter Writer);

    /// <summary>进程共享实例。</summary>
    public static WorkflowVisionImageSaveQueue Shared { get; } = new();

    private readonly object _gate = new();
    private readonly Queue<Job> _jobs = new();
    private readonly Dictionary<string, int> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _failures = new(StringComparer.Ordinal);
    private Thread? _worker;
    private bool _disposed;

    /// <summary>某节点尚未写完的张数。</summary>
    /// <param name="nodeId">节点标识。</param>
    public int Pending(string nodeId) { lock (_gate) return _pending.TryGetValue(nodeId, out var n) ? n : 0; }

    /// <summary>入队；该节点待写数达到容量时等待（不丢图）。</summary>
    /// <param name="nodeId">节点标识。</param><param name="frame">调用方已 Retain 的独立租约，所有权转交队列。</param>
    /// <param name="path">目标路径。</param><param name="options">写选项。</param><param name="writer">无状态写入实现。</param>
    /// <param name="capacity">该节点的队列容量。</param><param name="token">等待期间可取消；取消时租约由队列释放。</param>
    /// <returns>入队后该节点的待写张数。</returns>
    public int Enqueue(string nodeId, ImageFrame frame, string path, ImageWriteOptions options, IImageFileWriter writer, int capacity, CancellationToken token)
    {
        try
        {
            lock (_gate)
            {
                while (!_disposed && (_pending.TryGetValue(nodeId, out var n) ? n : 0) >= capacity)
                {
                    token.ThrowIfCancellationRequested();
                    Monitor.Wait(_gate, 50);
                }
                if (_disposed) throw new ObjectDisposedException(nameof(WorkflowVisionImageSaveQueue));
                _jobs.Enqueue(new Job(nodeId, frame, path, options, writer));
                _pending[nodeId] = (_pending.TryGetValue(nodeId, out var count) ? count : 0) + 1;
                if (_worker is null)
                {
                    _worker = new Thread(Run) { IsBackground = true, Name = "DP.Vision 存图", Priority = ThreadPriority.BelowNormal };
                    _worker.Start();
                }
                Monitor.PulseAll(_gate);
                return _pending[nodeId];
            }
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    /// <summary>取走某节点的后台失败说明。</summary>
    /// <param name="nodeId">节点标识。</param>
    public IReadOnlyList<string> TakeFailures(string nodeId)
    {
        if (!_failures.TryGetValue(nodeId, out var queue)) return Array.Empty<string>();
        var list = new List<string>();
        while (queue.TryDequeue(out var message)) list.Add(message);
        return list;
    }

    /// <summary>等待某节点的待写全部完成（测试与关机前使用）。</summary>
    /// <param name="nodeId">节点标识。</param><param name="timeout">最长等待。</param>
    /// <returns>是否已全部完成。</returns>
    public bool WaitIdle(string nodeId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        lock (_gate)
            while ((_pending.TryGetValue(nodeId, out var n) ? n : 0) > 0)
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) return false;
                Monitor.Wait(_gate, left < TimeSpan.FromMilliseconds(50) ? left : TimeSpan.FromMilliseconds(50));
            }
        return true;
    }

    private void Run()
    {
        while (true)
        {
            Job job;
            lock (_gate)
            {
                while (_jobs.Count == 0 && !_disposed) Monitor.Wait(_gate);
                if (_jobs.Count == 0) return;
                job = _jobs.Dequeue();
            }
            try { job.Writer.Write(job.Frame.Image, job.Path, job.Options); }
            catch (Exception error)
            {
                var queue = _failures.GetOrAdd(job.NodeId, _ => new ConcurrentQueue<string>());
                queue.Enqueue($"{job.Path}：{error.Message}");
                while (queue.Count > 32 && queue.TryDequeue(out _)) { }
            }
            finally
            {
                job.Frame.Dispose();
                lock (_gate)
                {
                    if (--_pending[job.NodeId] == 0) _pending.Remove(job.NodeId);
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    /// <summary>停止接收；已入队的图像继续写完后线程退出。</summary>
    public void Dispose()
    {
        lock (_gate) { _disposed = true; Monitor.PulseAll(_gate); }
    }
}

/// <summary>执行图像存储。</summary>
public sealed class SaveVisionImageNodeHandler : WorkflowNodeHandler<SaveVisionImageNodeModel>
{
    private static readonly ConcurrentDictionary<string, long> Sequences = new(StringComparer.Ordinal);
    private readonly WorkflowVisionImageSaveQueue _queue;
    private readonly Func<DateTime> _clock;
    private readonly Func<string, long?> _freeBytes;

    /// <summary>使用进程共享队列与系统时钟。</summary>
    public SaveVisionImageNodeHandler() : this(WorkflowVisionImageSaveQueue.Shared, () => DateTime.Now, FreeBytes) { }

    /// <summary>可替换队列、时钟和剩余空间查询（测试用）。</summary>
    /// <param name="queue">后台队列。</param><param name="clock">本地时钟。</param><param name="freeBytes">目录所在磁盘剩余字节；未知为空。</param>
    public SaveVisionImageNodeHandler(WorkflowVisionImageSaveQueue queue, Func<DateTime> clock, Func<string, long?> freeBytes)
    {
        _queue = queue; _clock = clock; _freeBytes = freeBytes;
    }

    private static long? FreeBytes(string folder)
    {
        try { var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder)); return string.IsNullOrEmpty(root) ? null : new System.IO.DriveInfo(root).AvailableFreeSpace; }
        catch (Exception error) when (error is ArgumentException or System.IO.IOException or UnauthorizedAccessException) { return null; }
    }

    /// <inheritdoc />
    protected override IEnumerable<WorkflowRuntimeCapabilityRequirement> GetRequiredCapabilities(SaveVisionImageNodeModel node) =>
        new[] { WorkflowRuntimeCapabilityRequirement.Require<IImageFileWriter>() };

    /// <inheritdoc/>
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(SaveVisionImageNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        var failures = _queue.TakeFailures(node.Id);
        if (failures.Count > 0)
            throw new System.IO.IOException($"后台存图有 {failures.Count} 张失败，例如 {failures[0]}");
        var frame = context.ResolveInput(node.Frame) ?? throw new InvalidOperationException("输入帧为空。");
        bool passed = (node.Passed.Source == WorkflowValueSource.Binding ? context.ResolveInput(node.Passed) : node.Passed.LiteralValue);
        WorkflowVisionImageSaveResult Skip(string reason) => new() { SkipReason = reason, Background = node.Background, Pending = _queue.Pending(node.Id) };
        if (node.Condition == EVisionImageSaveCondition.OnlyOk && !passed || node.Condition == EVisionImageSaveCondition.OnlyNg && passed)
            return Polyfill.FromResult(NodeExecutionResult.Continue(output: Skip("不满足存图条件")));
        if (node.MinimumFreeMegabytes > 0 && _freeBytes(node.Folder) is long free && free < node.MinimumFreeMegabytes * 1024L * 1024L)
            return Polyfill.FromResult(NodeExecutionResult.Continue(output: Skip($"磁盘剩余 {free / 1024 / 1024} MB，低于下限 {node.MinimumFreeMegabytes} MB")));

        var options = node.Options();
        long sequence = Sequences.AddOrUpdate(node.Id, 1, (_, value) => value + 1);
        string relative = VisionImageFileNames.Expand(node.FileNamePattern, _clock(), sequence, passed, string.IsNullOrWhiteSpace(node.Title) ? node.Id : node.Title, frame.FrameId);
        string path = System.IO.Path.Combine(node.Folder, relative + ImageFileWriting.Extension(node.Format));
        // 入队前就检查格式与布局，让配置错误在当拍报出，而不是变成后台失败。
        ImageFileWriting.Validate(frame.Image, path, options);
        if (node.Background)
        {
            var writer = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.image-write", (IImageFileWriter w) => w, cancellationToken);
            int pending = _queue.Enqueue(node.Id, frame.Retain(), path, options, writer, node.QueueCapacity, cancellationToken);
            return Polyfill.FromResult(NodeExecutionResult.Continue(output: new WorkflowVisionImageSaveResult { Saved = true, Path = path, Background = true, Pending = pending }));
        }
        long bytes = WorkflowVisionAlgorithmInvocation.Invoke(context, node.Algorithm, "opencv.image-write",
            (IImageFileWriter writer) => writer.Write(frame.Image, path, options, cancellationToken), cancellationToken);
        return Polyfill.FromResult(NodeExecutionResult.Continue(output: new WorkflowVisionImageSaveResult { Saved = true, Path = path, Bytes = bytes }));
    }
}
