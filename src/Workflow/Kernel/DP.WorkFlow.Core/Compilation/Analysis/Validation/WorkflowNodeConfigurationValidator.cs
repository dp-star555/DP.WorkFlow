using System.Reflection;

namespace DP.WorkFlow;

/// <summary>Validates node-owned configuration values before an execution plan is created.</summary>
internal static class WorkflowNodeConfigurationValidator
{
    /// <summary>Validates custom node rules and every nested <see cref="WorkflowInput{T}"/> configuration.</summary>
    internal static IReadOnlyList<WorkflowValidationError> Validate(IEnumerable<IWorkflowNodeModel> nodes)
    {
        Guard.NotNull(nodes);
        var diagnostics = new List<WorkflowValidationError>();
        var scope = nodes.ToArray();
        foreach (var node in scope)
        {
            if (node is IWorkflowNodeDocumentConfigurationValidator documentValidator)
                foreach (var message in Messages(() => documentValidator.ValidateDocumentConfiguration(scope)))
                    diagnostics.Add(Error(node, node.GetType().Name, message));
            if (node is IWorkflowNodeConfigurationValidator custom)
            {
                foreach (var message in Messages(custom.ValidateConfiguration))
                    diagnostics.Add(Error(node, node.GetType().Name, message));
            }
            ValidateObjectGraph(
                node,
                node,
                node.GetType().Name,
                new HashSet<object>(ReferenceEqualityComparer.Instance),
                depth: 0,
                diagnostics);
        }
        return diagnostics;
    }

    private static void ValidateObjectGraph(
        IWorkflowNodeModel node,
        object? instance,
        string path,
        ISet<object> visited,
        int depth,
        ICollection<WorkflowValidationError> diagnostics)
    {
        if (instance is null || depth > 5 || instance is string or WorkflowDocument || instance.GetType().IsValueType)
            return;
        if (!visited.Add(instance))
            return;

        foreach (var property in instance.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.CanRead || property.GetIndexParameters().Length != 0)
                continue;
            object? value;
            try
            {
                value = property.GetValue(instance);
            }
            catch (TargetInvocationException)
            {
                continue;
            }
            var propertyPath = $"{path}.{property.Name}";
            // 子画布节点由编译子文档时各自校验，不能把它们的错误记到复合节点上。
            if (value is WorkflowDocument)
                continue;
            var propertyType = property.PropertyType;
            if (propertyType.IsGenericType && propertyType.GetGenericTypeDefinition() == typeof(WorkflowInput<>))
            {
                if (value is null)
                {
                    diagnostics.Add(Error(node, propertyPath, "WorkflowInput 不能为空。"));
                    continue;
                }
                var validation = (string?)propertyType.GetMethod(nameof(WorkflowInput<object>.Validate))!.Invoke(value, null);
                if (!string.IsNullOrWhiteSpace(validation))
                    diagnostics.Add(Error(node, propertyPath, validation));
                continue;
            }
            if (value is System.Collections.IEnumerable sequence)
            {
                var index = 0;
                foreach (var item in sequence)
                    ValidateObjectGraph(node, item, $"{propertyPath}[{index++}]", visited, depth + 1, diagnostics);
            }
            else if (propertyType.Namespace?.StartsWith("DP.WorkFlow", StringComparison.Ordinal) == true)
            {
                ValidateObjectGraph(node, value, propertyPath, visited, depth + 1, diagnostics);
            }
        }
    }

    /// <summary>节点自己的校验：校验本身抛出参数类异常（例如 ROI 宽高为 0 时构造几何）也记成配置错误，而不是让整个编译失败。</summary>
    private static IEnumerable<string> Messages(Func<IEnumerable<string>> validate)
    {
        IReadOnlyList<string> messages;
        try { messages = validate().Where(message => !string.IsNullOrWhiteSpace(message)).ToArray(); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or FormatException or NotSupportedException)
        {
            messages = new[] { exception.Message };
        }
        return messages;
    }

    private static WorkflowValidationError Error(IWorkflowNodeModel node, string path, string message) => new(
        "WF030",
        $"节点 {node.Id} 的配置 {path} 无效：{WorkflowErrorText.Clean(message, node)}",
        node.Id);
}
