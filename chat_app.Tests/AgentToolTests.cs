using LlamaChatApp.Commands;
using LlamaChatApp.Services;
using LlamaChatApp.Services.Agent;
using LlamaChatApp.ViewModels;
using Moq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class AgentToolTests : IDisposable
{
    private readonly string _workspace;

    public AgentToolTests()
    {
        _workspace = Path.Combine(Path.GetTempPath(), $"LlamaChatAgent_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspace);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_workspace)) Directory.Delete(_workspace, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void Parser_ParsesValidAndFencedToolCalls_AndReportsMalformedJson()
    {
        string text = """
            Let me inspect that file.
            <tool_call>
            ```json
            {"tool": "read_file", "path": "src/App.cs", "start_line": 1, "end_line": 10}
            ```
            </tool_call>
            <tool_call>
            { not valid json }
            </tool_call>
            """;

        var parsed = AgentToolCallParser.Parse(text);

        Assert.Single(parsed.Calls);
        Assert.Equal("read_file", parsed.Calls[0].ToolName);
        Assert.Equal("src/App.cs", parsed.Calls[0].GetString("path"));
        Assert.Equal(1, parsed.Calls[0].GetInt("start_line"));
        Assert.Equal(10, parsed.Calls[0].GetInt("end_line"));
        Assert.Single(parsed.Errors);
    }

    [Fact]
    public void Parser_ReturnsEmptyForNormalAssistantResponse()
    {
        var parsed = AgentToolCallParser.Parse("Everything looks good, no changes needed.");
        Assert.False(parsed.HasCalls);
        Assert.False(parsed.HasErrors);
    }

    [Fact]
    public void Parser_HandlesMissingOpeningTagAndBareJsonToolCalls()
    {
        var missingOpen = AgentToolCallParser.Parse("{\"tool\": \"search_text\", \"query\": \"python\", \"pattern\": \"*\"}\n</tool_call>");
        Assert.Single(missingOpen.Calls);
        Assert.Equal("search_text", missingOpen.Calls[0].ToolName);

        var bareJson = AgentToolCallParser.Parse("```json\n{\"tool\": \"inspect_folder\", \"path\": \".\"}\n```");
        Assert.Single(bareJson.Calls);
        Assert.Equal("inspect_folder", bareJson.Calls[0].ToolName);

        var unrelatedJson = AgentToolCallParser.Parse("{\"tool\": \"not_a_real_tool\", \"foo\": \"bar\"}");
        Assert.False(unrelatedJson.HasCalls);
    }

    [Fact]
    public void Parser_ExtractsEmbeddedJsonWithProseAndTrailingCommas()
    {
        string response = "Sure! Let me inspect the repository first.\n{\"tool\": \"inspect_folder\", \"path\": \".\",}\nWait for results.";
        var parsed = AgentToolCallParser.Parse(response);

        Assert.Single(parsed.Calls);
        Assert.Equal("inspect_folder", parsed.Calls[0].ToolName);
        Assert.Equal(".", parsed.Calls[0].GetString("path"));
    }

    [Fact]
    public async Task AgentPromptHelper_IncludesCompactWorkspaceSnapshotAndIgnoresBinObj()
    {
        Directory.CreateDirectory(Path.Combine(_workspace, "bin"));
        await File.WriteAllTextAsync(Path.Combine(_workspace, "script.py"), "print('hi')");
        await File.WriteAllTextAsync(Path.Combine(_workspace, "bin", "drop.dll"), "x");

        string prompt = AgentPromptHelper.BuildAgentSystemPrompt("Be concise.", _workspace);

        Assert.Contains("Workspace files:", prompt);
        Assert.Contains("script.py", prompt);
        Assert.DoesNotContain("drop.dll", prompt);
    }

    [Fact]
    public async Task MainViewModel_AgentLoop_StopsAfterRepeatedIdenticalCalls()
    {
        var llamaMock = new Mock<ILLamaService>();
        var pdfMock = new Mock<IPdfService>();
        var dialogMock = new Mock<IDialogService>();
        var ragMock = new Mock<IRagService>();
        var settingsMock = new Mock<ISettingsService>();
        var storageMock = new Mock<IConversationStorageService>();
        var analyticsMock = new Mock<IAnalyticsService>();
        var speechMock = new Mock<ISpeechService>();
        var themeMock = new Mock<IThemeService>();

        settingsMock.Setup(s => s.CurrentSettings).Returns(new AppSettings());
        llamaMock.Setup(l => l.IsModelLoaded).Returns(true);
        llamaMock.Setup(l => l.ContextSize).Returns(2048);
        llamaMock.Setup(l => l.ModelName).Returns("test.gguf");
        llamaMock.Setup(l => l.ModelPath).Returns("test.gguf");
        ragMock.Setup(r => r.RetrieveRelevantContextAsync(
                It.IsAny<string>(), It.IsAny<IEnumerable<AttachedDocument>>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((string.Empty, new List<RagSnippet>()));

        var receivedPrompts = new List<string>();
        llamaMock.Setup(l => l.GenerateResponseWithMetricsAsync(
                It.IsAny<string>(), It.IsAny<LLama.Common.InferenceParams>(), It.IsAny<CancellationToken>()))
            .Returns((string prompt, LLama.Common.InferenceParams _, CancellationToken _) =>
            {
                receivedPrompts.Add(prompt);
                return YieldSingle("{\"tool\":\"list_files\",\"path\":\".\"}");
            });

        var vm = new MainViewModel(
            llamaMock.Object, pdfMock.Object, dialogMock.Object, ragMock.Object,
            settingsMock.Object, storageMock.Object, analyticsMock.Object,
            speechMock.Object, themeMock.Object);

        vm.IsModelLoaded = true;
        vm.AgentWorkspacePath = _workspace;
        vm.IsAgentModeEnabled = true;
        vm.UserInputText = "Find files";

        await ((AsyncRelayCommand)vm.SendMessageCommand).ExecuteAsync(null);

        Assert.Equal(3, receivedPrompts.Count);
        Assert.Contains("just ran this exact call", receivedPrompts[2]);
        Assert.Contains(vm.ChatMessages, m => m.Author == AppConstants.ROLE_SYSTEM && m.Text.Contains("repeated **list_files**"));
    }

    [Fact]
    public async Task Executor_ListReadSearch_WorkInsideWorkspaceAndIgnoreBinObj()
    {
        Directory.CreateDirectory(Path.Combine(_workspace, "src"));
        Directory.CreateDirectory(Path.Combine(_workspace, "bin"));
        await File.WriteAllTextAsync(Path.Combine(_workspace, "src", "Hello.cs"), "line1\npublic class HelloWorld {}\nline3");
        await File.WriteAllTextAsync(Path.Combine(_workspace, "bin", "ignored.txt"), "HelloWorld");

        var executor = new AgentToolExecutor();

        var listResult = await executor.ExecuteAsync(AgentToolCallParser.Parse("<tool_call>{\"tool\":\"list_files\"}</tool_call>").Calls[0], _workspace, true);
        Assert.True(listResult.Success);
        Assert.Contains("src/Hello.cs", listResult.Output);
        Assert.DoesNotContain("bin/ignored.txt", listResult.Output);

        var readResult = await executor.ExecuteAsync(AgentToolCallParser.Parse("<tool_call>{\"tool\":\"read_file\",\"path\":\"src/Hello.cs\",\"start_line\":2,\"end_line\":2}</tool_call>").Calls[0], _workspace, true);
        Assert.True(readResult.Success);
        Assert.Contains("2: public class HelloWorld {}", readResult.Output);

        var searchResult = await executor.ExecuteAsync(AgentToolCallParser.Parse("<tool_call>{\"tool\":\"search_text\",\"query\":\"helloworld\"}</tool_call>").Calls[0], _workspace, true);
        Assert.True(searchResult.Success);
        Assert.Contains("src/Hello.cs:2:", searchResult.Output);
        Assert.DoesNotContain("bin/ignored.txt", searchResult.Output);
    }

    [Fact]
    public async Task Executor_WriteAndEdit_RequireApproval_AndBlockPathTraversal()
    {
        var executor = new AgentToolExecutor();

        var writeCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"write_file\",\"path\":\"notes.txt\",\"content\":\"hello\"}</tool_call>").Calls[0];
        var rejected = await executor.ExecuteAsync(writeCall, _workspace, autoApproveEdits: false, confirmAction: (_, _) => false);
        Assert.False(rejected.Success);
        Assert.False(File.Exists(Path.Combine(_workspace, "notes.txt")));

        var approved = await executor.ExecuteAsync(writeCall, _workspace, autoApproveEdits: false, confirmAction: (_, _) => true);
        Assert.True(approved.Success);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(_workspace, "notes.txt")));

        var editCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"edit_file\",\"path\":\"notes.txt\",\"old_text\":\"hello\",\"new_text\":\"world\"}</tool_call>").Calls[0];
        var edited = await executor.ExecuteAsync(editCall, _workspace, autoApproveEdits: true);
        Assert.True(edited.Success);
        Assert.Equal("world", await File.ReadAllTextAsync(Path.Combine(_workspace, "notes.txt")));

        var escapeCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"read_file\",\"path\":\"../outside.txt\"}</tool_call>").Calls[0];
        var blocked = await executor.ExecuteAsync(escapeCall, _workspace, autoApproveEdits: true);
        Assert.False(blocked.Success);
        Assert.Contains("Access denied", blocked.Output);
    }

    [Fact]
    public async Task MainViewModel_AgentLoop_ExecutesToolAndContinuesToFinalAnswer()
    {
        await File.WriteAllTextAsync(Path.Combine(_workspace, "info.txt"), "secret-value-42");

        var llamaMock = new Mock<ILLamaService>();
        var pdfMock = new Mock<IPdfService>();
        var dialogMock = new Mock<IDialogService>();
        var ragMock = new Mock<IRagService>();
        var settingsMock = new Mock<ISettingsService>();
        var storageMock = new Mock<IConversationStorageService>();
        var analyticsMock = new Mock<IAnalyticsService>();
        var speechMock = new Mock<ISpeechService>();
        var themeMock = new Mock<IThemeService>();

        settingsMock.Setup(s => s.CurrentSettings).Returns(new AppSettings());
        llamaMock.Setup(l => l.IsModelLoaded).Returns(true);
        llamaMock.Setup(l => l.ContextSize).Returns(2048);
        llamaMock.Setup(l => l.ModelName).Returns("test.gguf");
        llamaMock.Setup(l => l.ModelPath).Returns("test.gguf");
        ragMock.Setup(r => r.RetrieveRelevantContextAsync(
                It.IsAny<string>(), It.IsAny<IEnumerable<AttachedDocument>>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((string.Empty, new List<RagSnippet>()));

        var receivedPrompts = new List<string>();
        int callCount = 0;
        llamaMock.Setup(l => l.GenerateResponseWithMetricsAsync(
                It.IsAny<string>(), It.IsAny<LLama.Common.InferenceParams>(), It.IsAny<CancellationToken>()))
            .Returns((string prompt, LLama.Common.InferenceParams _, CancellationToken _) =>
            {
                receivedPrompts.Add(prompt);
                callCount++;
                string output = callCount == 1
                    ? "<tool_call>{\"tool\":\"read_file\",\"path\":\"info.txt\"}</tool_call>"
                    : "The file contains secret-value-42.";
                return YieldSingle(output);
            });

        var vm = new MainViewModel(
            llamaMock.Object, pdfMock.Object, dialogMock.Object, ragMock.Object,
            settingsMock.Object, storageMock.Object, analyticsMock.Object,
            speechMock.Object, themeMock.Object);

        vm.IsModelLoaded = true;
        vm.AgentWorkspacePath = _workspace;
        vm.IsAgentModeEnabled = true;
        vm.UserInputText = "What is inside info.txt?";

        await ((AsyncRelayCommand)vm.SendMessageCommand).ExecuteAsync(null);

        Assert.Equal(2, receivedPrompts.Count);
        Assert.Contains("secret-value-42", receivedPrompts[1]);
        Assert.Contains(vm.ChatMessages, m => m.Author == AppConstants.ROLE_SYSTEM && m.Text.Contains("read_file"));
        Assert.Contains(vm.ChatMessages, m => m.Author == AppConstants.ROLE_ASSISTANT && m.Text.Contains("secret-value-42"));
    }

    [Fact]
    public async Task Executor_InspectFolderAndFileInfo_ReturnTreeSummaryAndMetadata()
    {
        Directory.CreateDirectory(Path.Combine(_workspace, "src"));
        Directory.CreateDirectory(Path.Combine(_workspace, "obj"));
        await File.WriteAllTextAsync(Path.Combine(_workspace, "src", "Program.cs"), "line1\nline2\nline3");
        await File.WriteAllTextAsync(Path.Combine(_workspace, "README.md"), "# Title");
        await File.WriteAllTextAsync(Path.Combine(_workspace, "obj", "temp.cache"), "ignored");

        var executor = new AgentToolExecutor();

        var inspectCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"inspect_folder\",\"path\":\".\",\"max_depth\":3}</tool_call>").Calls[0];
        var inspectResult = await executor.ExecuteAsync(inspectCall, _workspace, true);
        Assert.True(inspectResult.Success);
        Assert.Contains("Summary: 2 files, 1 folders", inspectResult.Output);
        Assert.Contains("Program.cs", inspectResult.Output);
        Assert.DoesNotContain("temp.cache", inspectResult.Output);

        var infoCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"file_info\",\"path\":\"src/Program.cs\"}</tool_call>").Calls[0];
        var infoResult = await executor.ExecuteAsync(infoCall, _workspace, true);
        Assert.True(infoResult.Success);
        Assert.Contains("Lines: 3", infoResult.Output);
        Assert.Contains("Extension: .cs", infoResult.Output);
    }

    [Fact]
    public async Task Executor_ReadFilesAndEditFiles_OperateInBatch()
    {
        await File.WriteAllTextAsync(Path.Combine(_workspace, "a.txt"), "alpha=1");
        await File.WriteAllTextAsync(Path.Combine(_workspace, "b.txt"), "beta=2");

        var executor = new AgentToolExecutor();

        var readBatch = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"read_files\",\"paths\":[\"a.txt\",\"b.txt\",\"missing.txt\"]}</tool_call>").Calls[0];
        var readResult = await executor.ExecuteAsync(readBatch, _workspace, true);
        Assert.True(readResult.Success);
        Assert.Contains("alpha=1", readResult.Output);
        Assert.Contains("beta=2", readResult.Output);
        Assert.Contains("NOT FOUND", readResult.Output);

        var editBatch = AgentToolCallParser.Parse("""
            <tool_call>
            {"tool":"edit_files","edits":[
                {"path":"a.txt","old_text":"alpha=1","new_text":"alpha=10"},
                {"path":"b.txt","old_text":"beta=2","new_text":"beta=20"}
            ]}
            </tool_call>
            """).Calls[0];
        var editResult = await executor.ExecuteAsync(editBatch, _workspace, autoApproveEdits: true);
        Assert.True(editResult.Success);
        Assert.Equal("alpha=10", await File.ReadAllTextAsync(Path.Combine(_workspace, "a.txt")));
        Assert.Equal("beta=20", await File.ReadAllTextAsync(Path.Combine(_workspace, "b.txt")));
    }

    [Fact]
    public async Task Executor_CreateDirectoryMoveAndDelete_RespectApprovalAndSandbox()
    {
        var executor = new AgentToolExecutor();

        var mkdirCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"create_directory\",\"path\":\"docs/api\"}</tool_call>").Calls[0];
        Assert.True((await executor.ExecuteAsync(mkdirCall, _workspace, autoApproveEdits: true)).Success);
        Assert.True(Directory.Exists(Path.Combine(_workspace, "docs", "api")));

        await File.WriteAllTextAsync(Path.Combine(_workspace, "draft.md"), "hello");
        var moveCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"move_file\",\"source\":\"draft.md\",\"destination\":\"docs/api/final.md\"}</tool_call>").Calls[0];
        Assert.False((await executor.ExecuteAsync(moveCall, _workspace, autoApproveEdits: false, confirmAction: (_, _) => false)).Success);
        Assert.True((await executor.ExecuteAsync(moveCall, _workspace, autoApproveEdits: true)).Success);
        Assert.True(File.Exists(Path.Combine(_workspace, "docs", "api", "final.md")));

        var delCall = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"delete_file\",\"path\":\"docs/api/final.md\"}</tool_call>").Calls[0];
        Assert.True((await executor.ExecuteAsync(delCall, _workspace, autoApproveEdits: true)).Success);
        Assert.False(File.Exists(Path.Combine(_workspace, "docs", "api", "final.md")));

        var escapeMove = AgentToolCallParser.Parse("<tool_call>{\"tool\":\"create_directory\",\"path\":\"../escaped\"}</tool_call>").Calls[0];
        var blocked = await executor.ExecuteAsync(escapeMove, _workspace, autoApproveEdits: true);
        Assert.False(blocked.Success);
        Assert.Contains("Access denied", blocked.Output);
    }

    private static async IAsyncEnumerable<(string Text, GenerationMetrics Metrics)> YieldSingle(string text)
    {
        await Task.Yield();
        yield return (text, new GenerationMetrics { TokenCount = 5, ElapsedTime = TimeSpan.FromMilliseconds(50), TokensPerSecond = 100 });
    }
}
