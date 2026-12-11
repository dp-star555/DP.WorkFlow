using DP.WorkFlow.UI;

namespace DP.WorkFlow.Tests;

public sealed class WorkflowDocumentWorkspaceTests
{
    [Fact]
    public void NewEditSaveAndOpen_TracksDirtyStateAndRecentFiles()
    {
        var catalog = new WorkflowNodeCatalog().RegisterStandardNodes();
        using var workspace = new WorkflowDocumentWorkspace(catalog);
        var navigator = workspace.New("Document");
        var filePath = Path.Combine(Path.GetTempPath(), $"workflow-ui-{Guid.NewGuid():N}.json");
        try
        {
            Assert.True(workspace.IsDirty);
            navigator.CurrentSession.AddNode("End", 300, 80);
            workspace.SaveAs(filePath);
            Assert.False(workspace.IsDirty);
            Assert.True(File.Exists(filePath));
            Assert.Equal(filePath, Assert.Single(workspace.RecentFiles));

            navigator.CurrentSession.AddNode("Action", 180, 80);
            Assert.True(workspace.IsDirty);
            var loadedNavigator = workspace.Open(filePath);

            Assert.False(workspace.IsDirty);
            Assert.Equal("Document", loadedNavigator.RootSession.Document.Name);
            Assert.Equal(2, loadedNavigator.RootSession.Document.Nodes.Count);
            Assert.Equal(filePath, Assert.Single(workspace.RecentFiles));
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public void NewWithContent_IsCleanAndCannotUndoBackToBlank()
    {
        var catalog = new WorkflowNodeCatalog().RegisterStandardNodes();
        using var workspace = new WorkflowDocumentWorkspace(catalog);
        var navigator = workspace.New("示例", session => session.Connect("Start", WorkflowPorts.Success, session.AddNode("End", 300, 80).Node.Id));

        // 示例 / 案例放好的内容是初始状态：不标“已修改”，也不能撤销回空白。
        Assert.False(workspace.IsDirty);
        Assert.False(navigator.RootSession.CanUndo);
        Assert.Equal(2, navigator.RootSession.Document.Nodes.Count);
        Assert.Single(navigator.RootSession.Document.Connections);

        navigator.RootSession.AddNode("Action", 180, 200);
        Assert.True(workspace.IsDirty);
    }
}
