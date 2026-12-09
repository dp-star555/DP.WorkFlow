using System.Windows.Forms;
using DP.WorkFlow.UI;

namespace DP.WorkFlow.Tests;

public sealed class NodeEditorTabsTests
{
    [Fact]
    public void WinFormsNodeEditor_ShowsParametersAndResultsAsTabs_WithoutHeaderFields()
    {
        Run(() =>
        {
            var (session, startId, actionId, _) = CreateSession();
            var model = new WorkflowNodeEditorModel(session, startId, actionId);
            using var dialog = new DP.WorkFlow.UI.WinForms.WorkflowNodeEditorDialog(model);
            dialog.CreateControl();

            // 左边页签：参数、输出（不再有右栏和“本节点提示”）。
            var tabs = Descendants(dialog).OfType<ModernUI.WinForms.ModernTabControl>().Single();
            Assert.Equal(new[] { "参数", "输出" }, tabs.TabPages.Cast<TabPage>().Select(page => page.Text));
            Assert.Equal(0, tabs.SelectedIndex);
            Assert.DoesNotContain(Descendants(dialog), control => control.Name is "nodeIdTextBox" or "titleTextBox" or "headerLayout");
            Assert.Contains(Descendants(tabs.TabPages[1]), control => control is ModernUI.WinForms.ModernDataGridView);
            Assert.DoesNotContain(Descendants(dialog).OfType<DP.WorkFlow.UI.WinForms.WorkflowCardHeader>(), header => header.Text == "本节点提示");
        });
    }

    [Fact]
    public void WinFormsNodeEditor_KeepsScriptOutsideTheLeftTabs()
    {
        Run(() =>
        {
            var (session, startId, _, scriptId) = CreateSession();
            var model = new WorkflowNodeEditorModel(session, startId, scriptId);
            using var dialog = new DP.WorkFlow.UI.WinForms.WorkflowNodeEditorDialog(model);
            dialog.CreateControl();

            var tabs = Assert.Single(Descendants(dialog).OfType<ModernUI.WinForms.ModernTabControl>());
            Assert.Equal(new[] { "Properties", WorkflowNodeResultPageProvider.PageId }, tabs.TabPages.Cast<TabPage>().Select(page => page.Name));
            Assert.Equal(0, tabs.SelectedIndex);
            Assert.DoesNotContain(Descendants(tabs), control => control is DP.WorkFlow.UI.WinForms.WorkflowCSharpScriptEditorControl);
            Assert.Contains(Descendants(dialog), control => control is DP.WorkFlow.UI.WinForms.WorkflowCSharpScriptEditorControl);
        });
    }

    [Fact]
    public void WinFormsNodeEditor_SubCanvasHasToolboxBoundToChildSession()
    {
        Run(() =>
        {
            var document = new WorkflowDocument { Name = "Block" };
            var session = new WorkflowDesignerSession(document, new WorkflowNodeCatalog().RegisterStandardNodes().RegisterCompositeNodes());
            var start = session.AddNode("Start", 20, 20);
            var block = session.AddNode("Block", 200, 20);
            var model = new WorkflowNodeEditorModel(session, start.Node.Id, block.Node.Id);
            using var dialog = new DP.WorkFlow.UI.WinForms.WorkflowNodeEditorDialog(model);
            dialog.CreateControl();

            var toolbox = Assert.Single(Descendants(dialog).OfType<DP.WorkFlow.UI.WinForms.WorkflowToolboxControl>());
            var designer = Assert.Single(Descendants(dialog).OfType<DP.WorkFlow.UI.WinForms.WorkflowDesignerControl>());
            Assert.NotNull(toolbox.Session);
            Assert.Same(designer.Session, toolbox.Session);
            Assert.NotSame(session, toolbox.Session);
        });
    }

    [Fact]
    public void RoiListModel_SelectsDeletesAndTogglesRoisSharedWithTheCanvas()
    {
        var node = new AnalyzeVisionColorNodeModel();
        using var frame = new DP.WorkFlow.Vision.UI.VisionFrameEditorPageModel(node);
        frame.Editor.Load(new DP.Vision.UI.RoiDocument(new[]
        {
            new DP.Vision.UI.RoiDefinition("a", new DP.Vision.RectangleGeometry(new DP.Vision.PointD(5, 5), 4, 2)),
            new DP.Vision.UI.RoiDefinition("b", new DP.Vision.EllipseGeometry(new DP.Vision.PointD(8, 8), 3, 2))
        }));
        var roi = new DP.WorkFlow.Vision.UI.VisionRoiListModel(frame);
        var changes = 0;
        roi.Changed += (_, _) => changes++;

        Assert.True(roi.IsAvailable);
        Assert.Equal(new[] { "矩形", "椭圆" }, roi.Items.Select(item => item.Shape));
        roi.Select("b");
        Assert.Equal("b", frame.Editor.SelectedId);
        roi.SetSelectedPurpose(DP.Vision.UI.ERoiPurpose.Exclude);
        roi.SetSelectedEnabled(false);
        var b = roi.Items.Single(item => item.Id == "b");
        Assert.Equal(("排除", false), (b.Purpose, b.Enabled));
        roi.Select("missing");
        Assert.Equal("b", roi.SelectedId);
        roi.DeleteSelected();
        Assert.Equal(new[] { "a" }, roi.Items.Select(item => item.Id));
        Assert.True(changes > 0);
    }

    [Fact]
    public void VisionRenderers_ContributeRoiListPanels()
    {
        Run(() =>
        {
            using var frame = new DP.WorkFlow.Vision.UI.VisionFrameEditorPageModel(new AnalyzeVisionColorNodeModel());
            var page = new WorkflowNodeEditorPageDescriptor("Image", "图像", WorkflowNodeEditorPageKind.Custom, 450, frame,
                RendererKey: DP.WorkFlow.Vision.UI.VisionFrameEditorPageProvider.RendererKey);
            // ROI 列表之外，所有视觉节点共用结果表格和直方图。
            var expected = new[] { ("Roi", "ROI列表"), ("ResultTable", "结果表格"), ("Histogram", "直方图") };
            var winForms = new DP.WorkFlow.Vision.UI.WinForms.VisionFrameEditorRenderer().CreateSidePanels(page).ToArray();
            Assert.Equal(expected, winForms.Select(p => (p.PanelId, p.Title)));
            foreach (var panel in winForms) panel.Content.Dispose();
            var wpf = new DP.WorkFlow.Vision.UI.Wpf.VisionFrameEditorRenderer().CreateSidePanels(page).ToArray();
            Assert.Equal(expected, wpf.Select(p => (p.PanelId, p.Title)));
        });
    }

    [Fact]
    public void WpfNodeEditor_ShowsParametersAndResultsAsTabs()
    {
        Run(() =>
        {
            var (session, startId, actionId, _) = CreateSession();
            var model = new WorkflowNodeEditorModel(session, startId, actionId);
            var window = new DP.WorkFlow.UI.Wpf.WorkflowNodeEditorWindow(model);
            try
            {
                var tabs = WpfDescendants(window).OfType<System.Windows.Controls.TabControl>().Single();
                Assert.Equal(new object[] { "参数", "输出" },
                    tabs.Items.Cast<System.Windows.Controls.TabItem>().Select(item => item.Header).ToArray());
                Assert.Contains(WpfDescendants(window), element => element is System.Windows.Controls.DataGrid);
            }
            finally { window.Close(); }
        });
    }

    private static (WorkflowDesignerSession Session, string StartId, string ActionId, string ScriptId) CreateSession()
    {
        var document = new WorkflowDocument { Name = "Tabs" };
        var session = new WorkflowDesignerSession(document, new WorkflowNodeCatalog().RegisterStandardNodes());
        var start = session.AddNode("Start", 20, 20);
        var action = session.AddNode("Action", 200, 20);
        var script = session.AddNode("CSharpScript", 380, 20);
        return (session, start.Node.Id, action.Node.Id, script.Node.Id);
    }

    private static void Run(Action action)
    {
        Exception? failure = null;
        var thread = UiTestThread.Create(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(UiTestThread.JoinBudgetSeconds)));
        Assert.Null(failure);
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static IEnumerable<System.Windows.DependencyObject> WpfDescendants(System.Windows.DependencyObject root)
    {
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
        {
            yield return child;
            foreach (var nested in WpfDescendants(child)) yield return nested;
        }
    }
}
