using System.IO;
using System.Text;

namespace DP.WorkFlow.Samples.Cases;

/// <summary>
/// 合成 ONNX 模型：不需要下载，也不需要训练，由代码按 ONNX 格式直接写出几层标准算子，
/// 用来验证 OCR 和深度学习节点的完整链路（读模型、预处理、推理、解码、坐标换算）。
/// 模型的“权重”是人为设定的，行为可以精确预期：
/// <list type="bullet">
/// <item>分类：全图平均亮度 → “暗/亮”两类。</item>
/// <item>检测：640×640 输入上 64×64 窗口（步长 32）的平均灰度够暗就输出一个框（YOLOv8 输出格式 [1, 4+类别, N]）。</item>
/// <item>分割：灰度高于 0.95（约 242）的像素为“亮点”。</item>
/// <item>文字行识别：用字体模板做归一化互相关，每列输出各字符的概率（PP-OCR 识别模型格式，内嵌字典，CTC 解码）。</item>
/// </list>
/// </summary>
public static partial class VisionCaseData
{
    /// <summary>检测模型的目标：800×600 图上 3 个 80×80 暗方块的左上角（等比缩放到 640 后正好落在 32 的网格上）。</summary>
    public static readonly (int X, int Y)[] DetectObjects = { (160, 140), (400, 220), (560, 380) };

    /// <summary>OCR 文字框：中心与宽高（像素），框内正好是 4 个字符的一行，高 48。</summary>
    public const double TextBoxX = 126, TextBoxY = 60, TextBoxWidth = 192, TextBoxHeight = 48;

    private static void EnsureModels(string root)
    {
        string D(params string[] parts) => Path.Combine(new[] { root, "2d", "deep" }.Concat(parts).ToArray());
        // 分类样图：同一场景整体调亮/调暗。
        Scene().Map((_, _, v) => Math.Min(255, v * 1.15 + 20)).Noise(2, 300).Save(D("classify", "1_bright.pgm"));
        Scene().Map((_, _, v) => v * .3).Noise(2, 301).Save(D("classify", "2_dark.pgm"));
        // 检测样图：3 个暗方块 + 一个不该检出的小暗点。
        var objects = new VisionCaseCanvas(800, 600, 210);
        foreach (var (x, y) in DetectObjects) objects.Rect(x + 40, y + 40, 80, 80, 0, 40);
        objects.Circle(700, 120, 10, 40).Noise(2, 302).Save(D("objects.pgm"));

        File.WriteAllBytes(D("classify.onnx"), Onnx.Classifier());
        File.WriteAllLines(D("classify.txt"), new[] { "暗", "亮" });
        File.WriteAllBytes(D("detect.onnx"), Onnx.Detector());
        File.WriteAllLines(D("detect.txt"), new[] { "方块" });
        File.WriteAllBytes(D("segment.onnx"), Onnx.Segmenter());
        File.WriteAllLines(D("segment.txt"), new[] { "亮点" });
        var templates = Font.Keys.OrderBy(c => c).ToDictionary(c => c, c =>
        {
            // 与字符图同样的画法：底 225、字 30，字符在 36×48 窗口里左上各留 3 像素。
            var canvas = new VisionCaseCanvas(TextWindowWidth, 48, 225);
            DrawGlyph(canvas, c, 3, 3);
            var values = new float[TextWindowWidth * 48];
            for (int y = 0; y < 48; y++) for (int x = 0; x < TextWindowWidth; x++) values[y * TextWindowWidth + x] = (float)(canvas.Gray(x, y) / 255 * 2 - 1);
            return values;
        });
        File.WriteAllBytes(D("ocr-rec.onnx"), Onnx.TextRecognizer(templates));
    }

    private const int TextWindowWidth = 36;

    /// <summary>最小 ONNX 写出器（protobuf 编码）与几个合成模型。</summary>
    private static class Onnx
    {
        private const int Float = 1, Int64 = 7;

        public static byte[] Classifier()
        {
            var g = new Graph();
            g.Input("images", 1, 3, 224, 224);
            g.Node("GlobalAveragePool", new[] { "images" }, "pooled");
            g.Node("Flatten", new[] { "pooled" }, "flat", a => a.Int("axis", 1));
            // logits：暗 = 20·(0.5 − 平均亮度)，亮 = 20·(平均亮度 − 0.5)（三通道平均）。
            g.Constant("w", new[] { 3, 2 }, Enumerable.Range(0, 3).SelectMany(_ => new[] { -20f / 3, 20f / 3 }).ToArray());
            g.Constant("b", new[] { 2 }, new[] { 10f, -10f });
            g.Node("MatMul", new[] { "flat", "w" }, "mm");
            g.Node("Add", new[] { "mm", "b" }, "logits");
            g.Output("logits", 1, 2);
            return Model(g);
        }

        public static byte[] Detector()
        {
            const int size = 640, window = 64, stride = 32, cells = (size - window) / stride + 1, n = cells * cells;
            var g = new Graph();
            g.Input("images", 1, 3, size, size);
            g.Node("ReduceMean", new[] { "images" }, "gray", a => a.Ints("axes", 1).Int("keepdims", 1));
            g.Node("AveragePool", new[] { "gray" }, "pool", a => a.Ints("kernel_shape", window, window).Ints("strides", stride, stride));
            // 置信度 = sigmoid(30·(0.4 − 窗口平均亮度))：整窗是暗目标 ≈ 1，半窗 ≈ 0.06，背景 ≈ 0。
            g.Constant("threshold", new[] { 1 }, new[] { .4f });
            g.Constant("gain", new[] { 1 }, new[] { 30f });
            g.Node("Sub", new[] { "threshold", "pool" }, "margin");
            g.Node("Mul", new[] { "margin", "gain" }, "scaled");
            g.Node("Sigmoid", new[] { "scaled" }, "score");
            g.Int64Constant("shape", 1, 1, n);
            g.Node("Reshape", new[] { "score", "shape" }, "scores");
            // 框：每个窗口中心，宽高 64（网络坐标）。
            var boxes = new float[4 * n];
            for (int j = 0; j < cells; j++)
                for (int i = 0; i < cells; i++)
                {
                    int k = j * cells + i;
                    boxes[k] = i * stride + window / 2; boxes[n + k] = j * stride + window / 2; boxes[2 * n + k] = window; boxes[3 * n + k] = window;
                }
            g.Constant("boxes", new[] { 1, 4, n }, boxes);
            g.Node("Concat", new[] { "boxes", "scores" }, "output0", a => a.Int("axis", 1));
            g.Output("output0", 1, 5, n);
            return Model(g);
        }

        public static byte[] Segmenter()
        {
            var g = new Graph();
            g.Input("images", 1, 3, "height", "width");
            g.Node("ReduceMean", new[] { "images" }, "gray", a => a.Ints("axes", 1).Int("keepdims", 1));
            g.Constant("threshold", new[] { 1 }, new[] { .95f });
            g.Node("Sub", new[] { "gray", "threshold" }, "bright");
            g.Node("Neg", new[] { "bright" }, "background");
            g.Node("Concat", new[] { "background", "bright" }, "masks", a => a.Int("axis", 1));
            g.Output("masks", 1, 2, "height", "width");
            return Model(g);
        }

        public static byte[] TextRecognizer(IReadOnlyDictionary<char, float[]> templates)
        {
            int count = templates.Count, area = TextWindowWidth * 48;
            var g = new Graph();
            g.Input("x", 1, 3, 48, "width");
            g.Node("ReduceMean", new[] { "x" }, "gray", a => a.Ints("axes", 1).Int("keepdims", 1));
            // 模板去均值、归一化；窗口也去均值归一化 → 归一化互相关 ρ ∈ [-1, 1]。
            var weights = new float[count * area];
            int c = 0;
            foreach (var template in templates.Values)
            {
                double mean = template.Average(), norm = Math.Sqrt(template.Sum(v => (v - mean) * (v - mean)));
                for (int i = 0; i < area; i++) weights[c * area + i] = (float)((template[i] - mean) / norm);
                c++;
            }
            g.Constant("templates", new[] { count, 1, 48, TextWindowWidth }, weights);
            g.Constant("ones", new[] { 1, 1, 48, TextWindowWidth }, Enumerable.Repeat(1f, area).ToArray());
            g.Node("Conv", new[] { "gray", "templates" }, "response");
            g.Node("Conv", new[] { "gray", "ones" }, "sum");
            g.Node("Mul", new[] { "gray", "gray" }, "square");
            g.Node("Conv", new[] { "square", "ones" }, "sum2");
            g.Constant("area", new[] { 1 }, new[] { (float)area });
            g.Constant("epsilon", new[] { 1 }, new[] { 1f });
            g.Node("Mul", new[] { "sum", "sum" }, "sumsq");
            g.Node("Div", new[] { "sumsq", "area" }, "meansq");
            g.Node("Sub", new[] { "sum2", "meansq" }, "variance");
            g.Node("Add", new[] { "variance", "epsilon" }, "variance_e");
            g.Node("Sqrt", new[] { "variance_e" }, "deviation");
            g.Node("Div", new[] { "response", "deviation" }, "rho");
            // 字符 logit = 40·(ρ − 0.9)；空白（CTC blank）恒为 0；末尾的空格类恒为 −30。
            g.Constant("level", new[] { 1 }, new[] { .9f });
            g.Constant("gain", new[] { 1 }, new[] { 40f });
            g.Constant("zero", new[] { 1 }, new[] { 0f });
            g.Constant("space", new[] { 1 }, new[] { 30f });
            g.Node("Sub", new[] { "rho", "level" }, "margin");
            g.Node("Mul", new[] { "margin", "gain" }, "chars");
            g.Node("Mul", new[] { "deviation", "zero" }, "blank");
            g.Node("Sub", new[] { "blank", "space" }, "spacing");
            g.Node("Concat", new[] { "blank", "chars", "spacing" }, "logits4", a => a.Int("axis", 1));
            g.Int64Constant("squeeze", 2);
            g.Node("Squeeze", new[] { "logits4", "squeeze" }, "logits3");
            g.Node("Transpose", new[] { "logits3" }, "steps", a => a.Ints("perm", 0, 2, 1));
            g.Node("Softmax", new[] { "steps" }, "probabilities", a => a.Int("axis", 2));
            g.Output("probabilities", 1, "steps", count + 2);
            return Model(g, ("character", string.Join("\n", templates.Keys)));
        }

        private static byte[] Model(Graph graph, params (string Key, string Value)[] metadata)
        {
            var w = new Writer();
            w.Int(1, 8);                                                    // ir_version
            w.String(2, "DP.WorkFlow 视觉验证平台");                          // producer_name
            w.Message(7, graph.Write);                                      // graph
            w.Message(8, o => { o.String(1, ""); o.Int(2, 13); });           // opset_import
            foreach (var (key, value) in metadata) w.Message(14, m => { m.String(1, key); m.String(2, value); });
            return w.ToArray();
        }

        private sealed class Graph
        {
            private readonly List<Action<Writer>> _nodes = new(), _initializers = new(), _inputs = new(), _outputs = new();

            public void Input(string name, params object[] dims) => _inputs.Add(w => ValueInfo(w, name, dims));
            public void Output(string name, params object[] dims) => _outputs.Add(w => ValueInfo(w, name, dims));

            public void Node(string op, string[] inputs, string output, Action<Attributes>? attributes = null) => _nodes.Add(w =>
            {
                foreach (var input in inputs) w.String(1, input);
                w.String(2, output);
                w.String(3, output);
                w.String(4, op);
                if (attributes is not null)
                {
                    var list = new Attributes();
                    attributes(list);
                    foreach (var a in list.Items) w.Message(5, a);
                }
            });

            public void Constant(string name, int[] dims, float[] values) => _initializers.Add(w =>
            {
                foreach (var d in dims) w.Int(1, d);
                w.Int(2, Float);
                w.String(8, name);
                var raw = new byte[values.Length * 4];
                Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
                if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("ONNX 原始数据为小端。");
                w.Bytes(9, raw);
            });

            public void Int64Constant(string name, params long[] values) => _initializers.Add(w =>
            {
                w.Int(1, values.Length);
                w.Int(2, Int64);
                w.String(8, name);
                var raw = new byte[values.Length * 8];
                Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
                w.Bytes(9, raw);
            });

            public void Write(Writer w)
            {
                foreach (var n in _nodes) w.Message(1, n);
                w.String(2, "synthetic");
                foreach (var i in _initializers) w.Message(5, i);
                foreach (var i in _inputs) w.Message(11, i);
                foreach (var o in _outputs) w.Message(12, o);
            }

            private static void ValueInfo(Writer w, string name, object[] dims)
            {
                w.String(1, name);
                w.Message(2, type => type.Message(1, tensor =>
                {
                    tensor.Int(1, Float);
                    tensor.Message(2, shape =>
                    {
                        foreach (var d in dims)
                            shape.Message(1, dim => { if (d is int value) dim.Int(1, value); else dim.String(2, (string)d); });
                    });
                }));
            }
        }

        private sealed class Attributes
        {
            public List<Action<Writer>> Items { get; } = new();

            public Attributes Int(string name, long value)
            {
                Items.Add(w => { w.String(1, name); w.Int(3, value); w.Int(20, 2); });
                return this;
            }

            public Attributes Ints(string name, params long[] values)
            {
                Items.Add(w => { w.String(1, name); foreach (var v in values) w.Int(8, v); w.Int(20, 7); });
                return this;
            }
        }

        private sealed class Writer
        {
            private readonly MemoryStream _stream = new();

            public byte[] ToArray() => _stream.ToArray();

            public void Int(int field, long value) { Tag(field, 0); Varint((ulong)value); }

            public void String(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));

            public void Bytes(int field, byte[] value) { Tag(field, 2); Varint((ulong)value.Length); _stream.Write(value, 0, value.Length); }

            public void Message(int field, Action<Writer> write)
            {
                var inner = new Writer();
                write(inner);
                Bytes(field, inner.ToArray());
            }

            private void Tag(int field, int wire)
            {
                Varint((ulong)((field << 3) | wire));
            }

            private void Varint(ulong value)
            {
                while (value >= 0x80) { _stream.WriteByte((byte)(value | 0x80)); value >>= 7; }
                _stream.WriteByte((byte)value);
            }
        }
    }
}
