// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ajsw.Agentic.Tools;
using Ajsw.Agentic.Tools.Context;

namespace Ajsw.Agentic.Tools.Shell;

/// <summary>
/// Runs a fixed, user-authored multi-step project command (build / test). The
/// model supplies NO command — it can only trigger the steps the human
/// configured in project settings, which is the core safety property that
/// replaces the free-form <c>bash</c> tool. Steps + per-step timeout come from
/// the host's step source, called fresh with the project root on each call,
/// so edits to the project config take effect without rebuilding.
///
/// Steps run in order and stop at the first non-zero exit. Each executed step
/// reports its name, command and exit code; its log is forwarded only when the
/// step failed OR the step opts in via <see cref="CommandStep.LogOnSucceed"/>.
/// Attached logs are head+tail-elided to bound context.
///
/// The full output of every executed step is kept in the project's
/// <see cref="CommandLogStore"/>; the summary line names the log number, which
/// the model reads with <see cref="CommandLogTool"/> (warnings of a successful
/// build, an error in the elided middle).
///
/// Gated as <see cref="ToolCategory.Execute"/>: the first call prompts; the
/// user typically grants "Allow project" once.
/// </summary>
public sealed class ProjectCommandTool : ITool
{
   private readonly string _name;
   private readonly string _description;
   private readonly Func<string, (IReadOnlyList<CommandStep> steps, int timeoutSec)> _stepSource;

   /// <param name="name">Tool name the model sees, e.g. "build".</param>
   /// <param name="description">Tool description the model sees.</param>
   /// <param name="stepSource">
   /// Called with the project root on every run; returns the configured steps
   /// and the per-step timeout in seconds.
   /// </param>
   public ProjectCommandTool(
      string name,
      string description,
      Func<string, (IReadOnlyList<CommandStep> steps, int timeoutSec)> stepSource)
   {
      _name        = name;
      _description = description;
      _stepSource  = stepSource ?? throw new ArgumentNullException(nameof(stepSource));
   }

   public string Name => _name;
   public string Description => _description;
   public ToolCategory Category => ToolCategory.Execute;
   public string ParametersJsonSchema => SCHEMA;

   public string ArgsPreview(JsonElement arguments) => "(runs the project's " + _name + " steps)";

   public async Task<ToolResult> ExecuteAsync(JsonElement arguments, ToolContext ctx)
   {
      var (steps, timeoutSec) = _stepSource(ctx.ProjectRoot);

      var runnable = new List<CommandStep>();
      foreach (var s in steps)
         if (!string.IsNullOrWhiteSpace(s.Command)) runnable.Add(s);

      if (runnable.Count == 0)
         return ToolResult.Error(
            "No " + _name + " steps configured for this project. " +
            "Ask the user to set them in Project settings.");

      var sb = new StringBuilder();
      int failedIndex = -1;
      var kept = new List<CommandLogStepInput>();

      // One command run per project at a time. Two sessions (or a session and
      // its subagent) building the same tree concurrently fight over the same
      // intermediate files, and each would report failures the other caused.
      // The wait is outside the step timeout, which only measures the steps.
      var gate = s_projectGates.GetOrAdd(ctx.ProjectRoot, _ => new SemaphoreSlim(1, 1));
      try
      {
         await gate.WaitAsync(ctx.Cancel).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
         return ToolResult.Error(_name + " cancelled while waiting for another build/test run of this project.");
      }

      try
      {
         for (int i = 0; i < runnable.Count; i++)
         {
            var step = runnable[i];
            var r    = await ShellRunner.RunAsync(step.Command, ctx, timeoutSec).ConfigureAwait(false);

            kept.Add(new CommandLogStepInput(StepLabel(step, i), step.Command, _ExitText(r, timeoutSec),
                                             r.Success, r.Truncated, r.Output));
            if (i > 0) sb.Append('\n');
            _AppendStep(sb, step, i, r, timeoutSec);

            if (!r.Success)
            {
               failedIndex = i;
               int remaining = runnable.Count - 1 - i;
               if (remaining > 0)
                  sb.Append("\n[").Append(remaining).Append(" later step(s) skipped]\n");
               break;
            }
         }
      }
      finally
      {
         gate.Release();
      }

      var log = CommandLogStore.For(ctx.ProjectRoot).Add(_name, kept, failedIndex, runnable.Count);

      // A summary on the FIRST line states the outcome and, on failure, exactly
      // which step failed — so it can't be misread as the first step failing.
      // The log number follows, with the warning/error line counts that tell
      // the model whether a successful run is worth a look.
      string summary;
      if (failedIndex < 0)
         summary = _name + ": all " + runnable.Count + " step(s) succeeded.";
      else
         summary = _name + " FAILED at step " + (failedIndex + 1) + "/" + runnable.Count +
                   " (\"" + StepLabel(runnable[failedIndex], failedIndex) + "\"). Earlier steps succeeded.";
      summary += " Log #" + log.Id + " (" + log.Lines.Length + " lines; " +
                 log.WarningLines + " mention warning, " + log.ErrorLines + " mention error)" +
                 " - read it with " + CommandLogTool.NAME + ".";

      var content = summary + "\n\n" + sb.ToString().TrimEnd('\n');
      return failedIndex < 0
         ? ToolResult.Ok(content)
         : new ToolResult { IsError = true, Content = content };
   }

   private static string StepLabel(CommandStep step, int index) =>
      string.IsNullOrWhiteSpace(step.Name) ? ("step " + (index + 1)) : step.Name;

   private void _AppendStep(StringBuilder sb, CommandStep step, int index, ShellResult r, int timeoutSec)
   {
      sb.Append('"').Append(StepLabel(step, index)).Append("\" -> ").Append(step.Command).Append('\n');
      sb.Append("Exit code: ").Append(_ExitText(r, timeoutSec)).Append('\n');

      bool attachLog = !r.Success || step.LogOnSucceed;
      if (attachLog)
      {
         var log = string.IsNullOrEmpty(r.Output)
            ? "(no output)"
            : ShellRunner.Elide(r.Output, HEAD_LINES, TAIL_LINES, HEAD_CHARS, TAIL_CHARS);
         if (r.Truncated) log += "\n[output exceeded the capture limit and was cut]";
         else if (log.Length < r.Output.Length)
            log += "\n[full output: the log named on the first line, via " + CommandLogTool.NAME + "]";
         sb.Append("Log:\n").Append(log).Append('\n');
      }
   }

   private static string _ExitText(ShellResult r, int timeoutSec)
   {
      if (r.TimedOut)  return "timed out after " + timeoutSec + "s (process killed)";
      if (r.Cancelled) return "cancelled";
      return r.ExitCode?.ToString() ?? "n/a";
   }

   // Per-project serialization of command runs, keyed by project root.
   private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> s_projectGates =
      new(StringComparer.OrdinalIgnoreCase);

   // Failure-output budget. Head catches root errors (C++); tail catches
   // summaries (dotnet/test). The char budgets bound the same ends for output
   // that does not break into lines — see ShellRunner.Elide.
   private const int HEAD_LINES = 120;
   private const int TAIL_LINES = 40;
   private const int HEAD_CHARS = 30_000;
   private const int TAIL_CHARS = 10_000;

   // No model-supplied arguments: the steps are fixed by the user.
   private const string SCHEMA = """
   {
      "type": "object",
      "properties": {},
      "additionalProperties": false
   }
   """;
}
