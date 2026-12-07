namespace DP.WorkFlow;

/// <summary>
/// 节点目录工厂新建节点（设计器添加）时应用的推荐默认值。
/// 属性初始值保留兼容默认：旧配方反序列化和直接构造都不经过这里，所以推荐值变化不会改动已有配方的缺省行为。
/// </summary>
public interface IWorkflowNewNodeDefaults
{
    /// <summary>在目录工厂创建实例后调用一次。</summary>
    void ApplyNewNodeDefaults();
}
