#!/usr/bin/env dotnet
// Claude Code PreToolUse hook: stops Claude from reading appsettings*.json (local secrets).
// Input and output format: https://code.claude.com/docs/en/hooks
// appsettings.json.template stays readable. Known limit: the hook reads the TEXT of a Bash
// command, so `grep -r Password .` reads the file without naming it and is not caught.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// appsettings.json, appsettings.Development.json, appsettings*.json, appsettings.* ...
// but not appsettings.json.template.
var secretFile = new Regex(
    @"appsettings(\.[\w-]+)?\.json(?![\w.])|appsettings[\w.-]*\*",
    RegexOptions.IgnoreCase);

JsonNode? input;
try
{
    input = JsonNode.Parse(Console.In.ReadToEnd());
}
catch (JsonException)
{
    return 0; // Invalid input: no decision, the normal permission flow decides.
}

var tool = input?["tool_name"]?.GetValue<string>();
var toolInput = input?["tool_input"];

string?[] fields = tool switch
{
    "Read" => [Field("file_path")],
    "Grep" => [Field("path"), Field("glob")],
    "Glob" => [Field("pattern"), Field("path")],
    "Bash" => [Field("command")],
    _ => [],
};

if (!fields.Any(f => f is not null && secretFile.IsMatch(f)))
{
    return 0;
}

var output = new JsonObject
{
    ["hookSpecificOutput"] = new JsonObject
    {
        ["hookEventName"] = "PreToolUse",
        ["permissionDecision"] = "deny",
        ["permissionDecisionReason"] =
            "appsettings.json is blocked: it holds local secrets. Use appsettings.json.template to see the config shape.",
    },
};
Console.WriteLine(output.ToJsonString());
return 0;

string? Field(string name) =>
    toolInput?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
