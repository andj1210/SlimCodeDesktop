// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using SlimCodeDesktop.Agents.Native;
using SlimCodeDesktop.Agents.Native.Mcp;
using SlimCodeDesktop.Agents.Native.Tools;
using SlimCodeDesktop.Core;
using Xunit;

namespace SlimCodeDesktop.Tests;

/// <summary>
/// The regular build must never give the model a shell; only the internal
/// YOLO build (-p:Yolo=true) does. Run the suite once per variant:
///   dotnet test Tests/SlimCodeDesktop.Tests
///   dotnet test Tests/SlimCodeDesktop.Tests -p:Yolo=true
/// </summary>
public sealed class ShellAccessTests
{
   private const string NO_SHELL = "NO general shell access";

   [Fact]
   public void BashTool_RegisteredOnlyInYoloBuild()
   {
      Assert.Equal(AppInfo.IsYolo, ToolRegistry.CreateFullDefaults().TryGet("bash", out _));
      Assert.Equal(AppInfo.IsYolo, ToolRegistry.CreateMcp(Array.Empty<McpServerHandle>()).TryGet("bash", out _));
      Assert.False(ToolRegistry.CreateExplorationDefaults().TryGet("bash", out _));
   }

   [Fact]
   public void AppName_MarksYoloBuild()
   {
      string expected = AppInfo.IsYolo ? "YOLO Code Desktop" : "SlimCode Desktop";
      Assert.StartsWith(expected, AppInfo.NameWithVersion);
   }

   [Fact]
   public void SessionPrompt_MatchesShellAccess()
   {
      using var tree = new TempTree();
      var prompt = NativeAgentSettings.BuildEffectiveSystemPrompt(
         new NativeAgentSettings().SystemPrompt, tree.Project, DateTime.Now);

      Assert.Equal(!AppInfo.IsYolo, prompt.Contains(NO_SHELL));
      Assert.Equal(AppInfo.IsYolo,  prompt.Contains("'bash' tool"));
   }

   [Fact]
   public void WriteSubagentPrompt_MatchesShellAccess()
   {
      using var tree = new TempTree();
      var prompt = NativeAgentSettings.BuildSubagentSystemPrompt(tree.Project, SubagentKind.Write);

      Assert.Equal(!AppInfo.IsYolo, prompt.Contains(NO_SHELL));
      Assert.Equal(AppInfo.IsYolo,  prompt.Contains("'bash' tool"));
   }
}
