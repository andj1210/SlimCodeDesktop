// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Text.Json;
using System.Threading.Tasks;
using SlimCodeDesktop.Agents.Native.Permissions;

namespace SlimCodeDesktop.Agents.Native.Tools;

/// <summary>
/// Mark the session as a long-horizon task: one expected to outlast a
/// context window. The mark is a safety net, not the mechanism. The intended
/// way across a context boundary is a handoff the model writes itself
/// (<see cref="StartNewSessionTool"/>); the mark covers the case where it
/// runs into the limit before doing so, and makes the host start the next
/// session from the recorded goal, the last task list and a head/tail
/// excerpt of the log.
///
/// Categorized as <see cref="ToolCategory.Read"/> for the same reason as
/// start_new_session, and registered under the same application setting.
/// </summary>
public sealed class MarkLongHorizonTool : ITool
{
   public const string NAME = "mark_long_horizon";

   /// <param name="mark">Apply the mark (enabled, goal) and answer with the
   /// tool result. Called on the loop's own thread.</param>
   public MarkLongHorizonTool(Func<bool, string, ToolResult> mark)
   {
      _mark = mark ?? throw new ArgumentNullException(nameof(mark));
   }

   public string Name => NAME;

   public string Description =>
      "Mark this session as a long-horizon task: work you expect to outlast one context " +
      "window. It is a safety net only. If the session then runs out of context before " +
      "you hand over with start_new_session, the host starts a new session by itself, " +
      "briefed with the 'goal' you give here, your last task list and an excerpt of the " +
      "start and end of this session's log. A handoff you write yourself is far better " +
      "than that automatic one, so keep checking context_usage. Call again to update the " +
      "goal; pass enabled=false to remove the mark. A session started from a marked " +
      "session is already marked.";

   public ToolCategory Category => ToolCategory.Read;

   public string ParametersJsonSchema => SCHEMA;

   public string ArgsPreview(JsonElement args)
   {
      if (!_Enabled(args)) return "off";
      var flat = _Goal(args).Replace('\n', ' ').Replace('\r', ' ');
      const int max = 120;
      return flat.Length <= max ? flat : flat.Substring(0, max) + "…";
   }

   public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx)
   {
      bool   enabled = _Enabled(args);
      string goal    = _Goal(args).Trim();
      if (enabled && goal.Length == 0)
         return Task.FromResult(ToolResult.Error(
            "'goal' is required: the objective and the definition of done, written for " +
            "an agent that has not seen this conversation"));

      return Task.FromResult(_mark(enabled, goal));
   }

   private static bool _Enabled(JsonElement args) =>
      !(args.ValueKind == JsonValueKind.Object &&
        args.TryGetProperty("enabled", out var v) && v.ValueKind == JsonValueKind.False);

   private static string _Goal(JsonElement args) =>
      args.ValueKind == JsonValueKind.Object &&
      args.TryGetProperty("goal", out var v) && v.ValueKind == JsonValueKind.String
         ? v.GetString() ?? ""
         : "";

   private const string SCHEMA = """
   {
      "type": "object",
      "properties": {
         "goal":    { "type": "string", "description": "The overall objective, its constraints and the definition of done, written for an agent that has not seen this conversation." },
         "enabled": { "type": "boolean", "description": "false removes the mark. Defaults to true." }
      },
      "required": ["goal"]
   }
   """;

   // -- fields -------------------------------------------------------------------

   private readonly Func<bool, string, ToolResult> _mark;
}
