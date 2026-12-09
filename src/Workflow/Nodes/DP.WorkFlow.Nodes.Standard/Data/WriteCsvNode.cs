using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;

namespace DP.WorkFlow;

/// <summary>数据记录节点的输出。</summary>
public sealed record WriteCsvResult(
    [property: DisplayName("文件")] string FilePath,
    [property: DisplayName("写入内容")] string Line);

/// <summary>
/// 每执行一次往 CSV 文件追加一行（生产数据、测量值、条码追溯）。
/// 文件路径可含 {date:yyyyMMdd} 按天/按班分文件；新文件先写表头，UTF-8 带 BOM，Excel 直接打开不乱码。
/// 同一进程内对同一文件的写入互斥，并行分支同时记录不会串行。
/// </summary>
[WorkflowNode("WriteCsv", DisplayName = "数据记录", Category = "2.Function/数据", OutputType = typeof(WriteCsvResult), Icon = "record")]
[WorkflowOutputPorts(WorkflowPorts.Success, FailurePort = true)]
public sealed class WriteCsvNodeModel : WorkflowNodeModel, IWorkflowNodeConfigurationValidator
{
    /// <summary>值槽位数。</summary>
    public const int SlotCount = 8;
    private static readonly char[] ColumnSeparators = { ',', '，' };

    /// <inheritdoc />
    public override string NodeType => "WriteCsv";

    /// <summary>文件路径模板。</summary>
    [WorkflowProperty("文件路径", "可含 {date:yyyyMMdd} 等时间占位符；相对路径相对于程序目录；目录不存在会自动创建。", Category = "文件")]
    public string FilePath { get; set; } = "Data/{date:yyyyMMdd}.csv";

    /// <summary>列名（逗号分隔），也决定使用几个值槽。</summary>
    [WorkflowProperty("列名", "用逗号分隔，最多 8 列；第 N 列写入“值N”。新文件第一行写列名。", Category = "文件")]
    public string Columns { get; set; } = "结果";

    /// <summary>是否在第一列写入时间。</summary>
    [WorkflowProperty("记录时间", "在第一列写入当前时间（yyyy-MM-dd HH:mm:ss.fff），列名为“时间”。", Category = "文件")]
    public bool AddTimestamp { get; set; } = true;

    /// <summary>浮点数小数位数。</summary>
    [WorkflowProperty("小数位数", "浮点数固定保留的小数位（0..15）；-1 表示原样写入。", Category = "文件")]
    public int DecimalPlaces { get; set; } = -1;

    /// <summary>第 1 列的值。</summary>
    [WorkflowProperty("值1", "绑定上游结果，写入第 1 列。", Category = "值")]
    public WorkflowInput<object?> Value1 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>第 2 列的值。</summary>
    [WorkflowProperty("值2", "绑定上游结果，写入第 2 列。", Category = "值")]
    public WorkflowInput<object?> Value2 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>第 3 列的值。</summary>
    [WorkflowProperty("值3", "绑定上游结果，写入第 3 列。", Category = "值")]
    public WorkflowInput<object?> Value3 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>第 4 列的值。</summary>
    [WorkflowProperty("值4", "绑定上游结果，写入第 4 列。", Category = "值")]
    public WorkflowInput<object?> Value4 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>第 5 列的值。</summary>
    [WorkflowProperty("值5", "绑定上游结果，写入第 5 列。", Category = "值")]
    public WorkflowInput<object?> Value5 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>第 6 列的值。</summary>
    [WorkflowProperty("值6", "绑定上游结果，写入第 6 列。", Category = "值")]
    public WorkflowInput<object?> Value6 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>第 7 列的值。</summary>
    [WorkflowProperty("值7", "绑定上游结果，写入第 7 列。", Category = "值")]
    public WorkflowInput<object?> Value7 { get; set; } = WorkflowInput<object?>.FromLiteral(null);
    /// <summary>第 8 列的值。</summary>
    [WorkflowProperty("值8", "绑定上游结果，写入第 8 列。", Category = "值")]
    public WorkflowInput<object?> Value8 { get; set; } = WorkflowInput<object?>.FromLiteral(null);

    /// <summary>第 <paramref name="index"/>（从 0 起）列的值槽。</summary>
    public WorkflowInput<object?> Slot(int index) => index switch
    {
        0 => Value1, 1 => Value2, 2 => Value3, 3 => Value4,
        4 => Value5, 5 => Value6, 6 => Value7, 7 => Value8,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    /// <summary>解析列名。</summary>
    public IReadOnlyList<string> ParseColumns() => (Columns ?? string.Empty)
        .Split(ColumnSeparators).Select(name => name.Trim()).Where(name => name.Length > 0).ToArray();

    /// <summary>把路径模板展开为绝对路径。</summary>
    /// <exception cref="FormatException">时间占位符无效。</exception>
    public string ResolvePath(DateTime now)
    {
        var path = WorkflowValueText.ExpandDate((FilePath ?? string.Empty).Trim(), now, escapeBraces: false);
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path));
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ValidateConfiguration()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(FilePath))
            errors.Add("文件路径不能为空。");
        else
        {
            try { _ = ResolvePath(DateTime.Now); }
            catch (Exception exception) when (exception is FormatException or ArgumentException or NotSupportedException or PathTooLongException)
            {
                errors.Add("文件路径无效：" + exception.Message);
            }
        }
        var columns = ParseColumns();
        if (columns.Count == 0)
            errors.Add("至少需要一列。");
        else if (columns.Count > SlotCount)
            errors.Add($"最多 {SlotCount} 列。");
        for (var i = 0; i < Math.Min(columns.Count, SlotCount); i++)
        {
            if (Slot(i) is not { Source: WorkflowValueSource.Binding, Binding: not null })
                errors.Add($"列“{columns[i]}”：值{i + 1} 必须绑定上游结果。");
        }
        if (DecimalPlaces < -1 || DecimalPlaces > 15)
            errors.Add("小数位数必须为 -1..15。");
        return errors;
    }

    /// <summary>把一行字段写成 CSV（含逗号、引号、换行的字段加引号，引号写成两个）。</summary>
    public static string ToCsvLine(IEnumerable<string> fields) => string.Join(",", fields.Select(Escape));

    private static string Escape(string field) =>
        field.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
}

/// <summary>执行数据记录；文件写不进去走失败出口。</summary>
/// <remarks>再执行一次会多写一行，因此不提供“就地恢复”，出事后由处理流程决定是否补记。</remarks>
public sealed class WriteCsvNodeHandler : WorkflowNodeHandler<WriteCsvNodeModel>
{
    private static readonly ConcurrentDictionary<string, object> FileLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    /// <inheritdoc />
    protected override ValueTask<NodeExecutionResult> ExecuteAsync(WriteCsvNodeModel node, IWorkflowNodeExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = node.ValidateConfiguration();
        if (errors.Count > 0)
            throw new InvalidOperationException("数据记录配置无效：" + string.Join("；", errors));
        var now = DateTime.Now;
        var columns = node.ParseColumns();
        var header = new List<string>();
        var fields = new List<string>();
        if (node.AddTimestamp)
        {
            header.Add("时间");
            fields.Add(now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture));
        }
        for (var i = 0; i < columns.Count; i++)
        {
            header.Add(columns[i]);
            fields.Add(WorkflowValueText.Format(context.ResolveInput(node.Slot(i)), node.DecimalPlaces));
        }
        var path = node.ResolvePath(now);
        var line = WriteCsvNodeModel.ToCsvLine(fields);
        Append(path, WriteCsvNodeModel.ToCsvLine(header), line);
        context.Trace("WriteCsv", $"已记录到 {path}。", new Dictionary<string, object?> { ["FilePath"] = path, ["Line"] = line });
        return Polyfill.FromResult(NodeExecutionResult.Continue(WorkflowPorts.Success, new WriteCsvResult(path, line)));
    }

    private static void Append(string path, string header, string line)
    {
        lock (FileLocks.GetOrAdd(path, _ => new object()))
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            // 其他程序（例如 Excel 只读打开）可以同时读；新文件或空文件先写 BOM 和表头。
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var isNew = stream.Length == 0;
            using var writer = new StreamWriter(stream, isNew ? Utf8WithBom : new UTF8Encoding(false));
            if (isNew)
                writer.Write(header + "\r\n");
            writer.Write(line + "\r\n");
        }
    }
}
