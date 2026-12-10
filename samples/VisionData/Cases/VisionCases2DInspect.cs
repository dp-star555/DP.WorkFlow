using System.IO;
using DP.Vision;
using DP.Vision.Algorithms;
using static DP.WorkFlow.Samples.Cases.VisionCaseBuilder;
using static DP.WorkFlow.Samples.Cases.VisionCaseCheck;
using T = DP.WorkFlow.Samples.Cases.VisionCaseTruth;

namespace DP.WorkFlow.Samples.Cases;

public static partial class VisionCaseLibrary
{
    private const string GroupInspect = "2D 缺陷与识别";
    private const string GroupDeep = "2D 文字识别与深度学习";

    private static IEnumerable<VisionCase> InspectCases()
    {
        yield return new VisionCase("2D-21", GroupInspect, "差异模型：多张合格样学习后检缺陷",
            "6 张合格样（亮度和噪声略有波动）训练差异模型；待测图 1 合格，待测图 2 有一个亮点和一条划痕。",
            """
            【场景】外观检测（印刷、丝印、表面），产品之间本来就有轻微差异，单张标准样比较（2D-06）误报多。

            【流程】逐张读待测图 → 差异模型（训练文件夹 = 合格样）→ 缺陷判定（来源 = 缺陷集，等级：任何缺陷 NG）。

            【原理】用多张对齐的合格样逐像素统计均值和波动范围，允许范围 = 均值 ± max(绝对容差, 相对容差 × 波动)；超出范围的像素连成缺陷，按面积过滤，并给出对比度。训练只在训练文件夹内容变化时重做（按文件时间和大小判断）。

            【看什么】第 1 张：无缺陷，判定 OK；第 2 张：缺陷 ≥ 2 个（亮点、划痕），判定 NG，结果表列出每个缺陷的位置、面积、对比度。

            【参数】绝对容差管“暗区噪声”，相对容差管“边缘附近的波动”（边缘处合格样之间差异本来就大）；合格样要覆盖正常的波动范围，数量一般 10~30 张。
            """,
            b =>
            {
                b.Folder("img", b.Data("2d", "variation", "test"), "逐张读待测图");
                var variation = b.Analyze<InspectVisionVariationNodeModel>("Vision.InspectVariation", "variation", "差异模型", "img");
                variation.TrainingFolder = b.Data("2d", "variation", "train"); variation.Extensions = ".pgm"; variation.AbsoluteTolerance = 25; variation.MinimumArea = 10;
                var judge = b.Analyze<JudgeVisionDefectsNodeModel>("Vision.JudgeDefects", "judge", "缺陷判定", "img");
                judge.Source = EVisionDefectSource.Defects; judge.Defects = b.From<VisionDefectSet>("variation");
                judge.Grades = new() { new WorkflowVisionDefectGradeRow { Name = "外观缺陷", AllowedCount = 0 } };
            },
            new[]
            {
                Ok("judge", "第 1 张（合格）", run: 0),
                Ng("judge", "第 2 张（亮点 + 划痕）", run: 1),
                Range("variation", "Count", 2, 10, "第 2 张缺陷个数", run: 1),
            }, runs: 2);

        yield return new VisionCase("2D-22", GroupInspect, "一维码读取与等级评定",
            "读 EAN-13 条码并核对内容，再按 ISO/IEC 15416 评定印刷等级（要求 C 级以上）。",
            """
            【场景】追溯码读取、包装条码质量抽检（码能读但印刷质量差，下游扫码会出问题）。

            【流程】读图 → 读码（一维码实现，期望 1 个，内容格式 13 位数字）→ 一维码等级（期望内容 = 6901234567892，最低等级 C）。

            【原理】读码节点在“条码”插件包里，可选 QR、DataMatrix、一维码等实现（OpenCV 或 HALCON）。等级评定沿多条扫描线取反射率剖面，按 ISO/IEC 15416 计算符号对比度、最小反射率、边缘对比度、调制比、缺陷、可解码性等参数，每项 A~F，取最差项为总等级。

            【看什么】读到 6901234567892；等级 A 或 B，OK。

            【注意】等级评定对照明和曝光敏感：过曝会让符号对比度下降。评定要求条码水平放置（或先用“几何变换”摆正）。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "barcode", "ean13.pgm"), "读条码图");
                var read = b.Analyze("Vision.ReadBarcode", "read", "读码", "img");
                Set(read, "Algorithm", new VisionAlgorithmSelection { ImplementationId = "opencv.barcode" });
                Set(read, "TextPattern", "^[0-9]{13}$");
                var grade = b.Analyze<GradeVisionBarcodeNodeModel>("Vision.GradeBarcode", "grade", "一维码等级", "img");
                grade.ExpectedText = T.Ean13; grade.MinimumGrade = EWorkflowBarcodeGrade.C;
            },
            new[]
            {
                Equal("read", "Text", T.Ean13, "读到的内容"),
                Equal("grade", "Text", T.Ean13, "评级时解码内容"),
                Ok("grade", "等级 ≥ C"),
            });

        yield return new VisionCase("2D-23", GroupInspect, "字符验证（OCV）",
            "参考字形库里每个字符一张图；第 1 张印的是 A1B2（OK），第 2 张最后一位错印成 8（NG）。",
            """
            【场景】生产日期、批号、型号等“内容已知”的字符：不需要识别出是什么，只需验证印得对不对、印得好不好。

            【流程】逐张读图 → 字符验证（期望文本 A1B2，字形文件夹，二值化取中值）。

            【原理】先把文本行分割成单个字符，再与字形库里对应字符的参考图逐一比较（归一化后的差异比例）；差异超过“最大差异”或字符数不对都判 NG，并指出哪一位出错。比 OCR 稳健：不会把 8 认成 B 却判 OK。

            【看什么】第 1 张 4 个字符都通过；第 2 张第 4 位（期望 2，实际 8）差异超限，NG。

            【参数】字形库：文件名就是字符（A.bmp、1.bmp），小写或特殊字符用码位命名（U+0061.bmp）；期望文本可绑定上游（例如从 MES 读的批号）。
            """,
            b =>
            {
                b.Folder("img", b.Data("2d", "ocv", "text"), "逐张读图").Extensions = ".bmp";
                var verify = b.Analyze<VerifyVisionCharactersNodeModel>("Vision.VerifyCharacters", "verify", "字符验证", "img");
                verify.ExpectedText = Value(T.Characters); verify.GlyphFolder = b.Data("2d", "ocv", "glyphs");
            },
            new[] { Ok("verify", "第 1 张 A1B2", run: 0), Ng("verify", "第 2 张 A1B8", run: 1) }, runs: 2);

        yield return new VisionCase("2D-24", GroupInspect, "模板分类：正反面识别",
            "用正面、反面两个模板做分类；两张来料图（带少量旋转）分别识别为“正面”“反面”。",
            """
            【场景】来料正反、型号混料、方向识别：类别不多、外观差异明显时，用模板分类比深度学习简单，不需要大量样本。

            【流程】（准备：从正面图、反面图各制作一个形状模板，发布到数据目录）逐张读图 → 模板分类（类别 正面;反面，角度 ±10°，最低分 0.7，最小分差 0.05）。

            【原理】每个模板在角度/缩放范围内各自匹配，按类别取最高分；最高分达到“最低分”且领先第二名“最小分差”的类别胜出，否则判为无法分类（NG）。同一类别可以放多个模板（不同批次外观）。所有模板必须用同一个匹配实现，分数才可比。

            【看什么】第 1 张 → 正面，第 2 张 → 反面；分差明显大于 0.05。

            【实际使用】在节点窗口的模板页框选样图制作模板；本案例在准备步骤里用相同的制作接口自动做好了。
            """,
            b =>
            {
                b.Folder("img", b.Data("2d", "classify", "scenes"), "逐张读图");
                var classify = b.Analyze<ClassifyVisionTemplatesNodeModel>("Vision.ClassifyTemplates", "classify", "正反面分类", "img");
                classify.Labels = "正面;反面"; classify.MinimumAngle = -10 * Math.PI / 180; classify.MaximumAngle = 10 * Math.PI / 180; classify.MinimumScore = .7;
                foreach (var (template, name) in classify.Templates.Zip(new[] { "front", "back" }, (t, n) => (t, n)))
                {
                    var pointer = b.Data("2d", "classify", "templates", name + ".path");
                    if (File.Exists(pointer)) template.Model.Settings["templatePath"] = File.ReadAllText(pointer).Trim();
                }
            },
            new[] { Equal("classify", "Label", "正面", "第 1 张", run: 0), Equal("classify", "Label", "反面", "第 2 张", run: 1) },
            runs: 2, prepare: PrepareClassifyTemplates);

        foreach (var deep in DeepCases()) yield return deep;
    }

    private const string SyntheticNote = """

        【关于模型】案例用的是程序生成的“合成模型”（数据目录 2d\deep 下的 .onnx）：几层标准 ONNX 算子加上人为设定的权重，行为可以精确预期，
        用来验证节点的完整链路（读模型、预处理、推理、解码、坐标换算），不代表真实模型的精度。换成自己的模型时，在节点里选模型文件，
        并按训练时的设置填写输入尺寸、缩放方式、通道顺序和归一化（缩放/均值/方差），类别名按模型输出顺序填写。
        """;

    private static IEnumerable<VisionCase> DeepCases()
    {
        static string? Missing(VisionCaseEnvironment e) => e.Has("onnx.dl-network") ? null : "没有加载 ONNX Runtime 推理插件（plugins\\dp.vision.ppocr）。";
        static void Model(VisionCaseBuilder b, AnalyzeVisionFrameNodeModel node, string file)
        {
            var path = b.Data("2d", "deep", file);
            Set(node, "ModelPath", path);
            var labels = Path.ChangeExtension(path, ".txt");
            if (File.Exists(labels)) Set(node, "Labels", string.Join(";", File.ReadAllLines(labels).Select(l => l.Trim()).Where(l => l.Length > 0)));
        }

        yield return new VisionCase("2D-25", GroupDeep, "文本行识别（OCR）",
            "逐张读两张字符图，在文字框里识别一行字符：第 1 张读出 A1B2，第 2 张读出 A1B8。",
            """
            【场景】内容未知的字符读取：序列号、批号、铭牌。与“字符验证”不同，识别不需要事先知道应该是什么字。

            【流程】逐张读图 → 识别单行文字（PP-OCR 识别模型格式，ONNX Runtime 推理，OpenCV 做行预处理）。文字框是图像页上画的一个矩形（可以带角度，也可以跟随坐标系）。

            【原理】文字框内的图像先按框的角度校正成水平的一行，缩放到高 48，再送入识别模型；模型对每一列输出各字符的概率，按 CTC 规则解码：
            相邻重复的字符合并，空白分隔，得到文本和每个字符的置信度。模型的字典内嵌在 ONNX 文件里。

            【看什么】第 1 张 → A1B2，第 2 张 → A1B8；置信度接近 100%。文字框画大了没关系，画小了切掉字符会漏读。
            """ + SyntheticNote + """

            本例的识别模型用字体模板做归一化互相关（相关系数高于 0.9 的列判为该字符），所以只认得样图字体里的 A、B、1、2、8。
            """,
            b =>
            {
                b.Folder("img", b.Data("2d", "ocv", "text"), "逐张读字符图");
                var ocr = b.Analyze("Vision.RecognizeTextLine", "ocr", "识别单行文字", "img");
                ocr.Regions = new() { Rect("文字框", VisionCaseData.TextBoxX, VisionCaseData.TextBoxY, VisionCaseData.TextBoxWidth, VisionCaseData.TextBoxHeight) };
                if (ocr.GetType().GetProperty("Algorithm")?.GetValue(ocr) is VisionAlgorithmSelection selection)
                    selection.Settings["modelPath"] = b.Data("2d", "deep", "ocr-rec.onnx");
            },
            new[]
            {
                Equal("ocr", "Recognition.Text", "A1B2", "第 1 张文本", run: 0), Range("ocr", "Recognition.Confidence", .95, 1, "第 1 张置信度", run: 0),
                Equal("ocr", "Recognition.Text", "A1B8", "第 2 张文本", run: 1),
            },
            runs: 2,
            unavailable: e => !e.Has("ppocr.recognize") ? "没有加载 PP-OCR 插件（plugins\\dp.vision.ppocr）。"
                : !e.Has("opencv.text-preprocess") ? "没有 OpenCV 文字行预处理实现。" : null);

        yield return new VisionCase("2D-26", GroupDeep, "深度学习分类",
            "逐张读一亮一暗两张图，分类模型输出“亮”和“暗”，置信度接近 100%。",
            """
            【场景】外观好坏、型号、朝向等难以用规则描述的分类。

            【流程】逐张读图 → 深度学习分类（输入 224×224 拉伸，像素比例 1/255，softmax，最低置信度 0.5）。

            【原理】图像缩放到模型输入尺寸，归一化后送入网络，输出每个类别的分数；softmax 转成概率，取最大者，低于最低置信度判 NG。
            """ + SyntheticNote + """

            本例的分类模型 = 全局平均池化 + 一个全连接层：平均亮度高于一半判“亮”，否则判“暗”。
            """,
            b =>
            {
                b.Folder("img", b.Data("2d", "deep", "classify"), "逐张读图");
                Model(b, b.Analyze("Vision.DeepClassify", "deep", "分类", "img"), "classify.onnx");
            },
            new[]
            {
                Equal("deep", "Label", "亮", "第 1 张", run: 0), Range("deep", "Score", .99, 1, "第 1 张置信度", run: 0),
                Equal("deep", "Label", "暗", "第 2 张", run: 1), Range("deep", "Score", .99, 1, "第 2 张置信度", run: 1),
            },
            runs: 2, unavailable: Missing);

        yield return new VisionCase("2D-27", GroupDeep, "深度学习检测",
            "800×600 图上 3 个暗方块和 1 个小暗点：检测模型（YOLOv8 输出格式）只检出 3 个方块，框的中心和大小换算回原图坐标后与真值一致。",
            """
            【场景】位置不固定、外观多变的目标计数和定位（异物、元件、缺陷）。

            【流程】读图 → 深度学习检测（输入 640×640，等比补边，置信度 0.25，NMS IoU 0.45，最多 100 个）。

            【原理】图像按 letterbox 缩放到 640×640（保持比例，上下补灰边），网络输出候选框和类别分数（[1, 4+类别数, N]，也支持 [1, N, 4+类别数]），
            按置信度过滤后做非极大值抑制（NMS）去重，框再从网络坐标换算回原图坐标（减去补边、除以缩放比例）。

            【看什么】3 个目标，中心与真值相差 < 2 像素，框宽约 80 像素；小暗点没有被检出。如果框整体偏移，多半是缩放方式（拉伸/等比补边）与模型训练时不一致。
            """ + SyntheticNote + """

            本例的检测模型在 64×64 窗口（步长 32）上取平均灰度，够暗就给高分；框固定为窗口大小。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "deep", "objects.pgm"), "读图");
                var detect = b.Analyze("Vision.DeepDetect", "deep", "检测", "img");
                Model(b, detect, "detect.onnx");
                Set(detect, "InputWidth", 640); Set(detect, "InputHeight", 640); Set(detect, "Resize", "Letterbox");
            },
            new[]
            {
                Equal("deep", "Count", 3, "目标数"),
                Near("中心最大偏差（像素）", r => VisionCaseData.DetectObjects.Max(o => Enumerable.Range(0, (int)r.Number("deep", "Count"))
                    .Min(i => Math.Sqrt(Math.Pow(r.Number("deep", $"Detections[{i}].Center.X") - (o.X + 40), 2) + Math.Pow(r.Number("deep", $"Detections[{i}].Center.Y") - (o.Y + 40), 2)))), 0, 2),
                Range("deep", "Detections[0].Width", 78, 82, "框宽"),
            },
            unavailable: Missing);

        yield return new VisionCase("2D-28", GroupDeep, "深度学习分割",
            "逐像素分割出图上的亮点缺陷，面积和位置与真值一致；分割区域可以直接接区域运算、连通域分析、缺陷判定。",
            """
            【场景】缺陷形状不规则、需要精确面积的检测（脏污、划伤、涂胶区域）。

            【流程】读图 → 深度学习分割（输入 640×480 拉伸，即原图分辨率）。

            【原理】网络输出每个像素属于各类别的分数（[1, 类别数, h, w]，第 0 类为背景），取最大类别得到标签图，再按类别转成区域；
            输出图比原图小时按比例换算回原图。

            【看什么】一个“亮点”区域，面积约 113 像素（半径 6 的圆），外接框中心在 (470, 330)。
            """ + SyntheticNote + """

            本例的分割模型逐像素比较灰度：高于 0.95（约 242）的算“亮点”。
            """,
            b =>
            {
                b.Image("img", b.Data("2d", "variation", "test", "2_defect.pgm"), "读图");
                var segment = b.Analyze("Vision.DeepSegment", "deep", "分割", "img");
                Model(b, segment, "segment.onnx");
                Set(segment, "InputWidth", 640); Set(segment, "InputHeight", 480);
            },
            new[]
            {
                Range("deep", "Area", 70, 160, "亮点面积"),
                Near("中心 X", r => r.Number("deep", "Segments[0].Region.Bounds.X") + r.Number("deep", "Segments[0].Region.Bounds.Width") / 2, 470, 2),
                Near("中心 Y", r => r.Number("deep", "Segments[0].Region.Bounds.Y") + r.Number("deep", "Segments[0].Region.Bounds.Height") / 2, 330, 2),
            },
            unavailable: Missing);
    }

    /// <summary>用正面、反面样图各制作一个形状模板，发布到数据目录，并记下清单路径。</summary>
    private static async Task PrepareClassifyTemplates(VisionCaseEnvironment environment, CancellationToken token)
    {
        const string model = "opencv.template-shape-model";
        var folder = Path.Combine(environment.DataRoot, "2d", "classify", "templates");
        if (!environment.Has(model)) throw new InvalidOperationException("没有模板形状匹配实现（" + model + "）。");
        var factory = environment.Algorithms.GetRequired(model).Factory as IVisionTemplateFactoryDescription
            ?? throw new InvalidOperationException("所选实现不支持模板制作。");
        foreach (var name in new[] { "front", "back" })
        {
            var pointer = Path.Combine(folder, name + ".path");
            if (File.Exists(pointer) && File.Exists(File.ReadAllText(pointer).Trim())) continue;
            var reader = new WorkflowVisionImageFileReader(environment.Runtime, new VisionAlgorithmSelection { ImplementationId = VisionCaseHosting.ImageReader });
            using var image = await reader.ReadAsync(Path.Combine(environment.DataRoot, "2d", "classify", name + ".pgm"), token).ConfigureAwait(false);
            using var frame = new ImageFrame("template-" + name, image);
            var definition = new VisionTemplateDefinition
            {
                SourceWidth = image.Info.Width, SourceHeight = image.Info.Height, X = 50, Y = 40, Width = 220, Height = 160,
                OriginX = 160, OriginY = 120, AxisAngleRadians = 0
            };
            var request = new VisionTemplateBuildRequest(frame, definition, null, new Dictionary<string, string>());
            using var plan = await environment.Runtime.PrepareAsync(new[] { new VisionAlgorithmRequest("template-build", typeof(IVisionTemplateBuilder),
                new VisionAlgorithmSelection { ImplementationId = factory.BuilderImplementationId }) }, null, token).ConfigureAwait(false);
            var build = await plan.InvokeAsync<IVisionTemplateBuilder, VisionTemplateBuild>("template-build", (builder, cancellation) => builder.BuildAsync(request, cancellation), token).ConfigureAwait(false);
            var relative = VisionTemplateStore.Publish(folder, Guid.NewGuid().ToString("N"), build, name == "front" ? "正面" : "反面", token);
            File.WriteAllText(pointer, Path.Combine(folder, relative));
        }
    }
}
