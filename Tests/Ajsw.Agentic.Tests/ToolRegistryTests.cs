// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using Ajsw.Agentic.Mcp;
using Ajsw.Agentic.Tools;
using Xunit;

namespace Ajsw.Agentic.Tests;

/// <summary>
/// The library's default tool sets never contain a free-form shell: a host
/// that wants one registers BashTool itself (SlimCode's YOLO build does, see
/// SlimCodeDesktop.Tests.ShellAccessTests).
/// </summary>
public sealed class ToolRegistryTests
{
   [Fact]
   public void DefaultSets_HaveNoShell()
   {
      Assert.False(ToolRegistry.CreateExplorationDefaults().TryGet("bash", out _));
      Assert.False(ToolRegistry.CreateFullDefaults().TryGet("bash", out _));
      Assert.False(ToolRegistry.CreateMcp(Array.Empty<McpServerHandle>()).TryGet("bash", out _));
   }

   [Fact]
   public void FullDefaults_HaveFileTools()
   {
      var r = ToolRegistry.CreateFullDefaults();
      foreach (var name in new[] { "read_file", "list_dir", "glob", "grep", "write_file", "edit_file" })
         Assert.True(r.TryGet(name, out _), name);
   }
}
