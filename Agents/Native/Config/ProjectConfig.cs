// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using Ajsw.Agentic.Mcp;
using Ajsw.Agentic.Tools.Context;
using Ajsw.Agentic.Tools.Shell;
using SlimCodeDesktop.Core;

namespace SlimCodeDesktop.Agents.Native.Config;

/// <summary>
/// Per-project, user-authored configuration. Holds the (multi-step) build and
/// test commands the native agent may invoke via the <c>build</c> / <c>test</c>
/// tools. A tool is exposed to the model only when its step list has at least
/// one runnable (non-empty) command.
/// </summary>
public sealed class ProjectConfig
{
   /// <summary>
   /// What this project's sessions are for. <see cref="ProjectKind.Mcp"/>
   /// swaps the built-in coding tools for the ones
   /// <see cref="McpServers"/> advertise; everything else about a session
   /// (transcript, resume, permission gate, mode pills) is unchanged.
   ///
   /// Written once, when the project is added, and never edited afterwards:
   /// the kind also selects the project's storage slug, so it is recorded in
   /// the sidebar's projects.json (which is readable before any per-project
   /// file can be located) and mirrored here for the agent side, which reaches
   /// it from a project path alone.
   /// </summary>
   public ProjectKind Kind { get; set; } = ProjectKind.Code;

   /// <summary>MCP servers this project's sessions connect to. Only read when
   /// <see cref="Kind"/> is <see cref="ProjectKind.Mcp"/>.</summary>
   public List<McpServerConfig> McpServers { get; set; } = new();

   public List<CommandStep> BuildSteps { get; set; } = new();
   public List<CommandStep> TestSteps  { get; set; } = new();

   /// <summary>
   /// Names of discovered skills to auto-load at the start of every new
   /// session for this project (their full instructions are injected before
   /// the first user turn). Resumed sessions don't re-trigger this — the
   /// skill bodies are already in their persisted history.
   /// </summary>
   public List<string> AutoLoadSkills { get; set; } = new();

   /// <summary>
   /// Suppress the skills catalog block in the system prompt (names +
   /// one-line descriptions of every discovered skill). Leans the prompt for
   /// projects where the model should not go shopping for skills on its own.
   ///
   /// Explicit loading is unaffected: <see cref="AutoLoadSkills"/> still
   /// injects bodies at session start, the session skill picker still works,
   /// and the <c>use_skill</c> tool stays registered so the user can name a
   /// skill in chat. Only the unsolicited advertisement goes away.
   /// </summary>
   public bool SkipSkillAnnouncement { get; set; }

   /// <summary>
   /// Per-folder narrowing of the file tools (see <see cref="FolderAccessPolicy"/>).
   /// Build / test steps are not affected. Only read for a code project.
   /// </summary>
   public List<FolderRule> FolderRules { get; set; } = new();

   /// <summary>Per-step timeout (seconds) applied to each build step.</summary>
   public int BuildTimeoutSec { get; set; } = 120;

   /// <summary>Per-step timeout (seconds) applied to each test step.</summary>
   public int TestTimeoutSec { get; set; } = 120;

   public ProjectConfig Clone()
   {
      var c = new ProjectConfig
      {
         Kind                  = Kind,
         BuildTimeoutSec       = BuildTimeoutSec,
         TestTimeoutSec        = TestTimeoutSec,
         SkipSkillAnnouncement = SkipSkillAnnouncement,
      };
      foreach (var s in BuildSteps) c.BuildSteps.Add(s.Clone());
      foreach (var s in TestSteps)  c.TestSteps.Add(s.Clone());
      foreach (var m in McpServers) c.McpServers.Add(m.Clone());
      c.AutoLoadSkills = new List<string>(AutoLoadSkills);
      c.FolderRules    = new List<FolderRule>(FolderRules);
      return c;
   }

   /// <summary>Rules a newly added code project starts with. The user can edit or remove them.</summary>
   public static List<FolderRule> DefaultFolderRules() => new()
   {
      new FolderRule(".git", FolderAccess.NoAccess, AnyDepth: true),
   };

   /// <summary>
   /// The policy for this project's file tools. Rules that cannot be parsed
   /// (only possible by hand-editing project.json; the setup dialog refuses
   /// them) lock the whole project instead of being dropped: a dropped rule
   /// would leave its folder open while the user believes it is protected.
   /// </summary>
   public FolderAccessPolicy BuildFolderPolicy()
   {
      if (Kind != ProjectKind.Code || FolderRules.Count == 0)
         return FolderAccessPolicy.Empty;
      try
      {
         return new FolderAccessPolicy(FolderRules);
      }
      catch (ArgumentException)
      {
         return new FolderAccessPolicy(new[] { new FolderRule(".", FolderAccess.NoAccess) });
      }
   }

   /// <summary>True if any step carries a non-empty command.</summary>
   public static bool HasRunnableSteps(IReadOnlyList<CommandStep> steps)
   {
      foreach (var s in steps)
         if (!string.IsNullOrWhiteSpace(s.Command)) return true;
      return false;
   }
}
