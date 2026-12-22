// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

namespace Ajsw.Agentic.Tools.Shell;

/// <summary>
/// One step of a project command (build / test). Steps run in order; the run
/// stops at the first non-zero exit. <see cref="LogOnSucceed"/> controls
/// whether the step's output is forwarded to the model when it succeeds —
/// failed steps always include their log.
/// </summary>
public sealed class CommandStep
{
   /// <summary>Friendly label shown to the model, e.g. "Setup", "Build".</summary>
   public string Name { get; set; } = "";

   /// <summary>
   /// Shell command line, run by the OS shell with cwd = project root.
   /// Authored by the user in their platform's syntax and stored verbatim, so
   /// a project set up on one OS won't necessarily run on another.
   /// </summary>
   public string Command { get; set; } = "";

   /// <summary>Attach this step's log to the model even when it succeeds.</summary>
   public bool LogOnSucceed { get; set; }

   public CommandStep Clone() => new()
   {
      Name         = Name,
      Command      = Command,
      LogOnSucceed = LogOnSucceed,
   };
}
