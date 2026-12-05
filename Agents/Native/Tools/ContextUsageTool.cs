// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using SlimCodeDesktop.Agents.Native.Permissions;

namespace SlimCodeDesktop.Agents.Native.Tools;

/// <summary>
/// What <see cref="ContextUsageTool"/> reports: the fill of one loop's
/// context window.
/// </summary>
/// <param name="UsedTokens">Tokens the conversation occupies now.</param>
/// <param name="WindowTokens">Context window configured for the loop's model
/// in the catalog; 0 when unknown.</param>
/// <param name="Estimated">True when <paramref name="UsedTokens"/> is a
/// character estimate rather than a provider-reported count.</param>
/// <param name="CanHandOff">True when start_new_session is available to this
/// loop, so the low-context advice can name it.</param>
public readonly record struct ContextUsageInfo(
   int UsedTokens, int WindowTokens, bool Estimated, bool CanHandOff);

/// <summary>
/// Lets the model ask how full its context window is. A model has no view of
/// its own token count, so without this it works until a request is rejected
/// (or silently truncated) at the limit, with whatever it was doing left
/// half-done.
///
/// Categorized as <see cref="ToolCategory.Read"/>: it has no side effects.
/// One instance per loop, built by the host with a probe closing over that
/// loop: a subagent has its own window and must not report its parent's.
/// </summary>
public sealed class ContextUsageTool : ITool
{
   /// <summary>
   /// From this fill on the result carries advice to wrap up. Well short of
   /// full on purpose: the model still needs room to finish the step in
   /// flight and to write a handoff or a closing report.
   /// </summary>
   public const int LOW_CONTEXT_PERCENT = 70;

   /// <param name="probe">Reads the loop's current fill. Called on the loop's
   /// own thread.</param>
   public ContextUsageTool(Func<ContextUsageInfo> probe)
   {
      _probe = probe ?? throw new ArgumentNullException(nameof(probe));
   }

   public string Name => "context_usage";

   public string Description =>
      "Report how much of your context window this conversation has used and how much " +
      "is left, in tokens. Takes no arguments. You cannot see your own token count " +
      "otherwise, and a conversation that reaches the limit is cut off mid-task: check " +
      "at natural checkpoints during long work and before reading large files.";

   public ToolCategory Category => ToolCategory.Read;

   public string ParametersJsonSchema => SCHEMA;

   public string ArgsPreview(JsonElement arguments) => "";

   public Task<ToolResult> ExecuteAsync(JsonElement arguments, ToolContext ctx)
   {
      ContextUsageInfo info;
      try
      {
         info = _probe();
      }
      catch (Exception ex)
      {
         return Task.FromResult(ToolResult.Error("context usage is unavailable: " + ex.Message));
      }
      return Task.FromResult(ToolResult.Ok(Format(info)));
   }

   /// <summary>The tool's result text for a reading.</summary>
   public static string Format(ContextUsageInfo info)
   {
      var inv = CultureInfo.InvariantCulture;
      var sb  = new StringBuilder();
      sb.Append("Context used: ").Append(info.Estimated ? "about " : "")
        .Append(info.UsedTokens.ToString("N0", inv));

      if (info.WindowTokens <= 0)
      {
         sb.Append(" tokens. The size of the context window is unknown.");
         return sb.ToString();
      }

      int percent = (int)Math.Round(100.0 * info.UsedTokens / info.WindowTokens);
      int left    = Math.Max(0, info.WindowTokens - info.UsedTokens);
      sb.Append(" of ").Append(info.WindowTokens.ToString("N0", inv))
        .Append(" tokens (").Append(percent.ToString(inv)).Append("%), about ")
        .Append(left.ToString("N0", inv)).Append(" tokens left.");
      if (info.Estimated)
         sb.Append(" Estimated from text length: the provider has not reported a token count yet.");

      if (percent >= LOW_CONTEXT_PERCENT)
      {
         sb.Append(info.CanHandOff
            ? "\nContext is running low. Finish the step you are on, then call " +
              "start_new_session with a complete handoff message. Do not wait until the " +
              "window is full: writing the handoff needs room too."
            : "\nContext is running low. Avoid reading large files in full, finish the " +
              "step you are on, and report what is done and what remains.");
      }
      return sb.ToString();
   }

   private const string SCHEMA = """
   {
      "type": "object",
      "properties": {}
   }
   """;

   // -- fields -------------------------------------------------------------------

   private readonly Func<ContextUsageInfo> _probe;
}
