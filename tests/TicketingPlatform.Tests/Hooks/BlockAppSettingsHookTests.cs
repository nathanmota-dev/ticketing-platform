using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TicketingPlatform.Tests.Hooks;

/// <summary>
/// Proves the Claude Code PreToolUse hook in .claude/hooks/block-appsettings.cs: sends the documented
/// input JSON (code.claude.com/docs/en/hooks) to the real script through stdin and checks the output.
/// </summary>
public class BlockAppSettingsHookTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string HookPath = Path.Combine(RepoRoot, ".claude", "hooks", "block-appsettings.cs");

    // Same shape as the docs example: common fields + tool_name, tool_input, tool_use_id.
    private static string Input(string toolName, object toolInput) => JsonSerializer.Serialize(new
    {
        session_id = "abc123",
        transcript_path = "/tmp/transcript.jsonl",
        cwd = RepoRoot,
        permission_mode = "default",
        hook_event_name = "PreToolUse",
        tool_name = toolName,
        tool_input = toolInput,
        tool_use_id = "toolu_01TEST",
    });

    // ---- Blocked ----

    public static TheoryData<string, object> Blocked => new()
    {
        { "Read", new { file_path = "/repo/appsettings.json" } },
        { "Read", new { file_path = "/repo/appsettings.Development.json" } },
        { "Read", new { file_path = "/repo/APPSETTINGS.JSON" } },
        { "Grep", new { pattern = "Password", path = "/repo/appsettings.json" } },
        { "Grep", new { pattern = "Password", glob = "**/appsettings*.json" } },
        { "Glob", new { pattern = "**/appsettings.json" } },
        { "Bash", new { command = "cat appsettings.json" } },
        { "Bash", new { command = "grep Password ./appsettings.json" } },
        { "Bash", new { command = "jq .Database appsettings.Production.json" } },
        { "Bash", new { command = "head -n5 appsettings*" } },
        { "Bash", new { command = "cat \"appsettings.json\"" } },
    };

    [Theory]
    [MemberData(nameof(Blocked))]
    public void Run_Denies_WhenToolTouchesAppSettings(string tool, object toolInput)
    {
        var (exitCode, output) = RunHook(Input(tool, toolInput));

        Assert.Equal(0, exitCode); // The decision goes in the JSON, with exit 0.
        var specific = JsonNode.Parse(output)!["hookSpecificOutput"]!;
        Assert.Equal("PreToolUse", specific["hookEventName"]!.GetValue<string>());
        Assert.Equal("deny", specific["permissionDecision"]!.GetValue<string>());
        Assert.Contains("appsettings", specific["permissionDecisionReason"]!.GetValue<string>());
    }

    // ---- Allowed ----

    public static TheoryData<string, object> Allowed => new()
    {
        { "Read", new { file_path = "/repo/README.md" } },
        { "Read", new { file_path = "/repo/appsettings.json.template" } },
        { "Read", new { file_path = "/repo/Common/AppSettingsExtensions.cs" } },
        { "Grep", new { pattern = "appsettings", path = "/repo/Program.cs" } },
        { "Bash", new { command = "dotnet test" } },
        { "Bash", new { command = "cp appsettings.json.template appsettings.json.bak" } },
        { "Bash", new { command = "cat appsettings.json.template" } },
        { "Edit", new { file_path = "/repo/appsettings.json" } }, // Outside the matcher: the hook does not decide.
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public void Run_StaysSilent_WhenToolDoesNotTouchAppSettings(string tool, object toolInput)
    {
        var (exitCode, output) = RunHook(Input(tool, toolInput));

        Assert.Equal(0, exitCode);
        Assert.Equal("", output); // No output: the normal permission flow decides.
    }

    // Known limit: the hook reads the TEXT of the command. `grep -r Password .` reads the file without naming it.
    [Fact]
    public void Run_DoesNotCatch_RecursiveGrepThatDoesNotNameTheFile()
    {
        var (_, output) = RunHook(Input("Bash", new { command = "grep -r Password ." }));

        Assert.Equal("", output);
    }

    [Fact]
    public void Run_StaysSilent_WhenInputIsInvalidJson()
    {
        var (exitCode, output) = RunHook("this is not json");

        Assert.Equal(0, exitCode);
        Assert.Equal("", output);
    }

    // ---- Settings ----

    [Fact]
    public void Settings_RegisterHookOnPreToolUse_AndEquivalentDenyRules()
    {
        var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot, ".claude", "settings.json")))!;
        var group = settings["hooks"]!["PreToolUse"]![0]!;
        var hook = group["hooks"]![0]!;

        Assert.Equal("Read|Grep|Glob|Bash", group["matcher"]!.GetValue<string>());
        Assert.Equal("command", hook["type"]!.GetValue<string>());
        // --file matters: without it, `dotnet run` next to a .csproj runs the API instead of the script.
        Assert.Contains(
            "dotnet run --file \"${CLAUDE_PROJECT_DIR}/.claude/hooks/block-appsettings.cs\"",
            hook["command"]!.GetValue<string>());
        Assert.Equal(
            ["Read(./appsettings.json)", "Read(./appsettings.*.json)"],
            settings["permissions"]!["deny"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    private static (int ExitCode, string Output) RunHook(string stdin)
    {
        var info = new ProcessStartInfo("dotnet", ["run", "--file", HookPath])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = RepoRoot,
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Write(stdin);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ticketing-platform.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
