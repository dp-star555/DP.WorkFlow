using System.Windows.Forms;
using DP.WorkFlow.UI;
using ModernUI.WinForms;

namespace DP.WorkFlow.Tests;

public sealed class StudioShellStyleTests
{
    [Fact]
    public void Studio_UsesModernSplittersTabsAndThemedLists()
    {
        Run(() =>
        {
            using var studio = new DP.WorkFlow.UI.WinForms.WorkflowStudioControl();
            var controls = Descendants(studio).ToArray();

            // 所有分栏都用主题分隔条（数量随布局演进，不在这里固定）。
            Assert.NotEmpty(controls.OfType<ModernSplitter>());
            Assert.All(controls.OfType<SplitContainer>(), split => Assert.IsType<ModernSplitter>(split));
            Assert.DoesNotContain(controls, control => control is TabControl or TreeView && control.GetType().Namespace != typeof(ModernTheme).Namespace
                && control.Parent?.GetType().Namespace != typeof(ModernTheme).Namespace);
            // 列表和树跟随工作台当前主题（调色板可切换，不固定为深色）；卡片里的控件以卡片色为底。
            var modern = DP.WorkFlow.UI.WinForms.WorkflowWinFormsTheme.Modern;
            void Themed(ModernTheme theme) => Assert.Contains(theme, new[] { modern, modern with { Background = modern.Container } });
            Assert.All(controls.OfType<ModernListView>(), list => Themed(list.Theme));
            Themed(Assert.Single(controls.OfType<ModernTreeView>()).Theme);
        });
    }

    [Fact]
    public void Toolbar_UsesIconButtonsAndIconMenuItems()
    {
        Run(() =>
        {
            using var studio = new DP.WorkFlow.UI.WinForms.WorkflowStudioControl();
            var toolbar = Descendants(studio).OfType<ModernToolStrip>().Single();
            var buttons = toolbar.Items.OfType<ToolStripButton>().ToDictionary(item => item.Name ?? string.Empty);

            foreach (var name in new[] { "_saveButton", "_undoButton", "_redoButton" })
            {
                Assert.Equal(ToolStripItemDisplayStyle.Image, buttons[name].DisplayStyle);
                Assert.NotNull(buttons[name].Image);
                Assert.False(string.IsNullOrWhiteSpace(buttons[name].ToolTipText));
            }
            Assert.DoesNotContain("_upButton", buttons.Keys);
            // 右边的命令按钮带文字（设计稿：适合画布、自动布局、对齐、校验、调试运行）。
            var commands = Descendants(studio).OfType<ModernButton>()
                .Where(button => !string.IsNullOrEmpty(button.Name)).ToDictionary(button => button.Name);
            foreach (var name in new[] { "fitButton", "autoLayoutButton", "alignButton", "validateButton", "_runButton" })
                Assert.False(string.IsNullOrWhiteSpace(commands[name].Text));
            Assert.Equal(ModernButtonType.Primary, commands["_runButton"].ButtonType);
            Assert.All(toolbar.Items.OfType<ToolStripDropDownButton>().SelectMany(menu => menu.DropDownItems.Cast<ToolStripItem>()),
                item => Assert.NotNull(item.Image));
        });
    }

    [Fact]
    public void Toolbox_FiltersNodesBySearchText()
    {
        Run(() =>
        {
            using var toolbox = new DP.WorkFlow.UI.WinForms.WorkflowToolboxControl
            {
                Session = new WorkflowDesignerSession(new WorkflowDocument { Name = "Toolbox" },
                    new WorkflowNodeCatalog().RegisterStandardNodes())
            };
            var tree = Descendants(toolbox).OfType<ModernTreeView>().Single();
            var search = Descendants(toolbox).OfType<ModernInput>().Single();
            var all = Leaves(tree.Nodes).Count();

            search.Text = "延时";

            var filtered = Leaves(tree.Nodes).ToArray();
            Assert.NotEmpty(filtered);
            Assert.True(filtered.Length < all);
            Assert.All(filtered, node => Assert.Contains("延时", node.Text + node.ToolTipText));
            search.Text = string.Empty;
            Assert.Equal(all, Leaves(tree.Nodes).Count());
        });
    }

    private static IEnumerable<TreeNode> Leaves(TreeNodeCollection nodes) =>
        nodes.Cast<TreeNode>().SelectMany(node => node.Tag is null ? Leaves(node.Nodes) : new[] { node });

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
}
