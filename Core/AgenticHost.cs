// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Generic;
using System.IO;
using Ajsw.Agentic.Mcp;
using Ajsw.Agentic.Skills;
using Ajsw.Agentic.Tools;
using Ajsw.Agentic.Tools.Shell;
using SlimCodeDesktop.Agents.Native;
using SlimCodeDesktop.Agents.Native.Skills;

namespace SlimCodeDesktop.Core;

/// <summary>
/// Glue between the app and the Ajsw.Agentic library: the app-specific
/// values the library takes from its host (paths, settings, identity) and the
/// app's tool sets.
/// </summary>
public static class AgenticHost
{
   /// <summary>
   /// Point the library's static hooks at the app. Call once at startup, after
   /// <see cref="AppPaths.Initialize"/>.
   /// </summary>
   public static void Configure()
   {
      SkillStore.GlobalSkillsDirProvider     = _GlobalSkillsDir;
      SkillStore.ProjectSkillFoldersProvider = () => NativeAgentSettings.Current.ProjectSkillFolders ?? "";
      SkillStore.IntrinsicSkillsProvider     = IntrinsicSkills.For;
   }

   /// <summary>The identity this app reports to MCP servers.</summary>
   public static McpClientInfo McpClient => new(AppInfo.Name, AppInfo.Version);

   /// <summary>
   /// <see cref="ToolRegistry.CreateFullDefaults"/> plus, in the internal YOLO
   /// build only, the free-form bash tool.
   /// </summary>
   public static ToolRegistry CreateFullDefaults()
   {
      var r = ToolRegistry.CreateFullDefaults();
      _AddYoloTools(r);
      return r;
   }

   /// <summary>
   /// <see cref="ToolRegistry.CreateMcp"/> plus, in the internal YOLO build
   /// only, the free-form bash tool.
   /// </summary>
   public static ToolRegistry CreateMcp(IEnumerable<McpServerHandle> handles)
   {
      var r = ToolRegistry.CreateMcp(handles);
      _AddYoloTools(r);
      return r;
   }

   // -- private --------------------------------------------------------------

   private static string? _GlobalSkillsDir()
   {
      var root = AppPaths.AppDataRootOrNull;
      if (root == null) return null;
      return Path.Combine(root, "skills");
   }

   private static void _AddYoloTools(ToolRegistry r)
   {
#if YOLO
      // Internal YOLO build only (see the .csproj): free-form shell access,
      // to measure what the restriction costs. Never in a release build.
      r.Register(new BashTool());
#endif
   }
}
