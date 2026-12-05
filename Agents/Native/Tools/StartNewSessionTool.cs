// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Text.Json;
using System.Threading.Tasks;
using SlimCodeDesktop.Agents.Native.Permissions;

namespace SlimCodeDesktop.Agents.Native.Tools;

/// <summary>
/// Hand the remaining work to a fresh session and end this one. The model
/// writes the new session's first user message itself; the host sends it on
/// the user's behalf once the current run has ended.
///
/// The tool only records the request. Its result carries
/// <see cref="ToolResult.EndsTurn"/>, which makes the loop stop after this
/// block of tool calls, and the host starts the new session when the run has
/// unwound (see <c>NativeAgentView.LongHorizon.cs</c>). The ended session
/// keeps a well-formed history, so a later user message revives it.
///
/// Categorized as <see cref="ToolCategory.Read"/>: it touches neither disk
/// nor processes, and the feature as a whole is opt-in through the
/// "Allow long horizon" application setting. Only registered while that
/// setting is on, and only for a session's own loop, never for a subagent.
/// </summary>
public sealed class StartNewSessionTool : ITool
{
   public const string NAME = "start_new_session";

   /// <param name="request">Record the handoff (message, optional title) and
   /// answer with the tool result: an <see cref="ToolResult.EndsTurn"/> result
   /// when accepted, an error the model can act on when not. Called on the
   /// loop's own thread.</param>
   public StartNewSessionTool(Func<string, string?, ToolResult> request)
   {
      _request = request ?? throw new ArgumentNullException(nameof(request));
   }

   public string Name => NAME;

   public string Description =>
      "Hand the remaining work over to a NEW session with an empty context window and " +
      "end this one. This is a FINAL action: once it succeeds this session is closed and " +
      "you get no further turn, so finish or drop everything else first and make it the " +
      "only tool call of your turn. 'message' is sent to the new agent as its first user " +
      "message, on the user's behalf. The new agent sees nothing of this conversation, " +
      "so write a complete, self-contained brief: the user's original goal and " +
      "constraints, what is done (with file paths), what remains and in which order, " +
      "decisions made and why, and how to verify the result. Use it when your context " +
      "window is running low (see context_usage) while work remains, or when the user " +
      "asks for a new session.";

   public ToolCategory Category => ToolCategory.Read;

   public string ParametersJsonSchema => SCHEMA;

   public string ArgsPreview(JsonElement args)
   {
      string title = _String(args, "title");
      if (!string.IsNullOrWhiteSpace(title)) return title.Trim();
      var flat = _String(args, "message").Replace('\n', ' ').Replace('\r', ' ');
      const int max = 120;
      return flat.Length <= max ? flat : flat.Substring(0, max) + "…";
   }

   public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx)
   {
      string message = _String(args, "message");
      if (string.IsNullOrWhiteSpace(message))
         return Task.FromResult(ToolResult.Error(
            "'message' is required: the complete brief for the new session"));

      string title = _String(args, "title");
      return Task.FromResult(_request(message.Trim(),
                                      string.IsNullOrWhiteSpace(title) ? null : title.Trim()));
   }

   private static string _String(JsonElement args, string name) =>
      args.ValueKind == JsonValueKind.Object &&
      args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
         ? v.GetString() ?? ""
         : "";

   private const string SCHEMA = """
   {
      "type": "object",
      "properties": {
         "message": { "type": "string", "description": "First user message of the new session: a complete, self-contained brief (goal, constraints, what is done, what remains, decisions, how to verify). The new agent cannot see this conversation." },
         "title":   { "type": "string", "description": "Short name for the new session, shown in the session list. Optional." }
      },
      "required": ["message"]
   }
   """;

   // -- fields -------------------------------------------------------------------

   private readonly Func<string, string?, ToolResult> _request;
}
