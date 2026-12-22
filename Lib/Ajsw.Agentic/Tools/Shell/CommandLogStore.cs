// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Ajsw.Agentic.Tools.Context;

namespace Ajsw.Agentic.Tools.Shell;

/// <summary>
/// The output of one step of a project command, as handed to
/// <see cref="CommandLogStore.Add"/>.
/// </summary>
public readonly record struct CommandLogStepInput(
   string Name,
   string Command,
   string ExitText,
   bool   Success,
   bool   Truncated,
   string Output);

/// <summary>
/// One step inside a kept log. <see cref="FirstLine"/> / <see cref="LineCount"/>
/// address the step's output in <see cref="CommandLog.Lines"/> (0-based; the
/// step's header line sits right before <see cref="FirstLine"/>).
/// </summary>
public sealed class CommandLogStep
{
   public string Name      { get; init; } = "";
   public string Command   { get; init; } = "";
   public string ExitText  { get; init; } = "";
   public bool   Success   { get; init; }
   public bool   Truncated { get; init; }
   public int    FirstLine { get; init; }
   public int    LineCount { get; init; }
}

/// <summary>
/// The full output of one project command run (build, test, later custom
/// commands), kept so the model can read past what the tool result inlined.
///
/// All steps are joined into ONE line array with a header line per step, so
/// line numbers are unique across the run and a grep hit can be followed up
/// with a range read without naming the step.
/// </summary>
public sealed class CommandLog
{
   /// <summary>Per-project number, shown to the model as <c>#Id</c>.</summary>
   public int      Id          { get; init; }
   /// <summary>The command's tool name, e.g. "build".</summary>
   public string   Command     { get; init; } = "";
   public DateTime Finished    { get; init; }
   /// <summary>Index into <see cref="Steps"/> of the failed step, or -1.</summary>
   public int      FailedStep  { get; init; } = -1;
   /// <summary>Steps configured; more than <see cref="Steps"/> when a failure skipped the rest.</summary>
   public int      TotalSteps  { get; init; }
   public IReadOnlyList<CommandLogStep> Steps { get; init; } = Array.Empty<CommandLogStep>();
   public string[] Lines       { get; init; } = Array.Empty<string>();
   /// <summary>Lines that mention "warning" / "error" - a hint, not a parse.</summary>
   public int      WarningLines { get; init; }
   public int      ErrorLines   { get; init; }

   public bool Success => FailedStep < 0;

   internal long Chars { get; init; }
   internal long Seq   { get; init; }
}

/// <summary>
/// Keeps the last few command logs of each project in memory.
///
/// Isolation: there is one store per project root and a caller only ever gets
/// the store of its own <see cref="ToolContext.ProjectRoot"/>. Logs of another
/// project are not filtered out, they are unreachable. Numbering is per project
/// too, so ids leak nothing about other projects. Sessions (and subagents) of
/// the same project share the store.
///
/// Logs live in memory only - they can carry tokens and paths - and are lost
/// when the app exits. Two limits bound them: <see cref="MAX_LOGS_PER_PROJECT"/>
/// per project, and <see cref="MAX_TOTAL_CHARS"/> across all projects, past
/// which the oldest log anywhere is dropped.
/// </summary>
public sealed class CommandLogStore
{
   public const int  MAX_LOGS_PER_PROJECT = 12;
   public const long MAX_TOTAL_CHARS      = 50_000_000;   // ~100 MB as UTF-16

   // One lock for every store: Add has to look across projects to apply the
   // global ceiling, and the work under it is small (the split happens outside).
   private static readonly object s_lock = new();

   // Case-insensitive where the file system usually is, so "C:\Proj" and
   // "c:\proj" are one project on Windows - but "/proj/App" and "/proj/app"
   // stay two on Linux.
   private static readonly Dictionary<string, CommandLogStore> s_stores =
      new(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
             ? StringComparer.OrdinalIgnoreCase
             : StringComparer.Ordinal);

   private static long s_seq;
   private static long s_totalChars;

   private static readonly Regex s_warning = new(@"\bwarning\b",
      RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
   private static readonly Regex s_error   = new(@"\berror\b",
      RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

   // -- fields -----------------------------------------------------------------

   private readonly List<CommandLog> _logs = new();   // oldest first
   private int _nextId = 1;

   private CommandLogStore() { }

   // -- public -----------------------------------------------------------------

   /// <summary>The store of <paramref name="projectRoot"/>, created on first use.</summary>
   public static CommandLogStore For(string projectRoot)
   {
      if (string.IsNullOrWhiteSpace(projectRoot))
         throw new ArgumentException("project root is required", nameof(projectRoot));

      var key = _NormalizeRoot(projectRoot);
      lock (s_lock)
      {
         if (!s_stores.TryGetValue(key, out var store))
         {
            store = new CommandLogStore();
            s_stores[key] = store;
         }
         return store;
      }
   }

   /// <summary>Keep one run's output and return it with its new number.</summary>
   public CommandLog Add(string command, IReadOnlyList<CommandLogStepInput> steps, int failedStep, int totalSteps)
   {
      // Split and count outside the lock - a 10 MB log takes a moment.
      var lines    = new List<string>();
      var outSteps = new List<CommandLogStep>(steps.Count);
      int warnings = 0, errors = 0;
      long chars   = 0;

      for (int i = 0; i < steps.Count; i++)
      {
         var s = steps[i];
         lines.Add("==== step " + (i + 1) + "/" + totalSteps + " \"" + s.Name + "\" -> " + s.Command +
                   " (exit: " + s.ExitText + ") ====");
         int first = lines.Count;

         if (!string.IsNullOrEmpty(s.Output))
         {
            // Same line rule as ShellRunner.Elide: a bare '\r' (progress bar
            // redraw) is a break too.
            var split = s.Output.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int n = split.Length;
            if (n > 0 && split[n - 1].Length == 0) n--;   // trailing newline
            for (int k = 0; k < n; k++)
            {
               var line = split[k];
               lines.Add(line);
               chars += line.Length;
               if (s_warning.IsMatch(line)) warnings++;
               if (s_error.IsMatch(line))   errors++;
            }
         }
         if (s.Truncated)
            lines.Add("[output exceeded the capture limit and was cut]");

         outSteps.Add(new CommandLogStep
         {
            Name      = s.Name,
            Command   = s.Command,
            ExitText  = s.ExitText,
            Success   = s.Success,
            Truncated = s.Truncated,
            FirstLine = first,
            LineCount = lines.Count - first,
         });
      }

      lock (s_lock)
      {
         var log = new CommandLog
         {
            Id           = _nextId++,
            Command      = command,
            Finished     = DateTime.Now,
            FailedStep   = failedStep,
            TotalSteps   = totalSteps,
            Steps        = outSteps,
            Lines        = lines.ToArray(),
            WarningLines = warnings,
            ErrorLines   = errors,
            Chars        = chars,
            Seq          = ++s_seq,
         };
         _logs.Add(log);
         s_totalChars += chars;

         while (_logs.Count > MAX_LOGS_PER_PROJECT)
            _RemoveAt(0);
         _EnforceGlobalCeiling(log);
         return log;
      }
   }

   /// <summary>The log with that number, or null when unknown or dropped.</summary>
   public CommandLog? Get(int id)
   {
      lock (s_lock)
      {
         foreach (var l in _logs)
            if (l.Id == id) return l;
         return null;
      }
   }

   /// <summary>Kept logs, newest first.</summary>
   public IReadOnlyList<CommandLog> List()
   {
      lock (s_lock)
      {
         var copy = new List<CommandLog>(_logs);
         copy.Reverse();
         return copy;
      }
   }

   // -- private ----------------------------------------------------------------

   private static string _NormalizeRoot(string root)
   {
      var full = Path.GetFullPath(root);
      var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
      // Keep a bare root ("/" or "C:\") intact.
      return trimmed.Length == 0 || trimmed.EndsWith(':') ? full : trimmed;
   }

   private void _RemoveAt(int index)
   {
      s_totalChars -= _logs[index].Chars;
      _logs.RemoveAt(index);
   }

   // Drop the oldest log of any project until the total fits. The log just
   // added is never dropped, even when it alone is over the ceiling - the
   // model was just told its number.
   private static void _EnforceGlobalCeiling(CommandLog keep)
   {
      while (s_totalChars > MAX_TOTAL_CHARS)
      {
         CommandLogStore? owner = null;
         int  index  = -1;
         long oldest = long.MaxValue;
         foreach (var store in s_stores.Values)
         {
            for (int i = 0; i < store._logs.Count; i++)
            {
               var l = store._logs[i];
               if (!ReferenceEquals(l, keep) && l.Seq < oldest)
               {
                  oldest = l.Seq;
                  owner  = store;
                  index  = i;
               }
            }
         }
         if (owner == null) return;
         owner._RemoveAt(index);
      }
   }
}
