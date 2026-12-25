using System;
using System.Threading;
using System.Threading.Tasks;

namespace LlamaChatApp.Services.Agent;

public interface IAgentToolExecutor
{
    Task<AgentToolResult> ExecuteAsync(
        AgentToolCall call,
        string workspaceRoot,
        bool autoApproveEdits,
        Func<string, string, bool>? confirmAction = null,
        CancellationToken cancellationToken = default);
}
