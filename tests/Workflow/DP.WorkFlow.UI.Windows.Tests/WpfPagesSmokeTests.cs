using DP.WorkFlow.Persistence.Json;
using DP.WorkFlow.UI.Wpf;

namespace DP.WorkFlow.Tests;

/// <summary>WPF 运行页、提示页、运行日志页、流程库页能在空数据下创建、刷新和显示。</summary>
public sealed class WpfPagesSmokeTests
{
    [Fact]
    public void MonitoringAndLibraryPages_CreateRefreshAndShowEmptyState()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"workflow-wpf-pages-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        Exception? failure = null;
        var thread = UiTestThread.Create(() =>
        {
            try
            {
                var catalog = new WorkflowNodeCatalog().RegisterStandardNodes();
                using var center = new WorkflowRunCenter(catalog, new WorkflowNodeHandlerCatalog().RegisterStandardNodeHandlers());
                var book = new WorkflowRunLogBook();

                var run = new WorkflowRunPage(center, catalog);
                var runWithLibrary = new WorkflowRunPage(center, catalog, library: new WorkflowFlowLibrary(directory));
                var notices = new WorkflowNoticeCenterPage(center);
                var log = new WorkflowRunLogPage(book);
                var tabs = new System.Windows.Controls.TabControl();
                foreach (var page in new WorkflowPage[] { run, runWithLibrary, notices, log })
                    tabs.Items.Add(new System.Windows.Controls.TabItem { Header = page.GetType().Name, Content = page });
                var window = new System.Windows.Window
                {
                    Content = tabs, Width = 1280, Height = 760, Left = -10000, Top = -10000, ShowInTaskbar = false
                };
                try
                {
                    window.Show();
                    foreach (System.Windows.Controls.TabItem item in tabs.Items)
                    {
                        tabs.SelectedItem = item;
                        window.UpdateLayout();
                        ((WorkflowPage)item.Content).RefreshPage(canOperate: true, force: true);
                    }
                    Assert.Null(run.FlowName);
                    Assert.False(run.FaultPanelVisible);
                    Assert.False(run.ShowFlow("missing"));
                    Assert.Equal(0, notices.ShownCount);
                    Assert.Empty(log.Lines);
                    Assert.Null(log.HistoryEntry);
                    Assert.Null(runWithLibrary.FlowName);
                    runWithLibrary.CanEdit = false;
                    runWithLibrary.RefreshPage(canOperate: false, force: false);
                }
                finally
                {
                    window.Close();
                    run.Dispose();
                    runWithLibrary.Dispose();
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.True(thread.Join(TimeSpan.FromSeconds(UiTestThread.JoinBudgetSeconds)), "WPF pages thread timed out.");
            Assert.Null(failure);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
        }
    }
}
