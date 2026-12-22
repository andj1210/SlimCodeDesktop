// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Ajsw.Agentic.Chat;
using Ajsw.Agentic.Llm;
using Ajsw.Agentic.LongHorizon;
using Ajsw.Agentic.Loop;
using Ajsw.Agentic.Permissions;
using Ajsw.Agentic.Tools;

using SlimCodeDesktop.Agents.Native;
using SlimCodeDesktop.Agents.Native.Permissions;
using SlimCodeDesktop.Agents.Native.Sessions;
using SlimCodeDesktop.Core;
using SlimCodeDesktop.Views.Native;

namespace SlimCodeDesktop.Views;

/// <summary>
/// Long-horizon work: carrying a task across context windows.
///
/// Three tools, the last two behind the "Allow long horizon" application
/// setting:
///   - <c>context_usage</c> tells the model how full its window is;
///   - <c>start_new_session</c> ends the session and starts the next one
///     with a message the model wrote (a handoff);
///   - <c>mark_long_horizon</c> makes the host do that by itself when the
///     session hits the context limit without a handoff.
///
/// Either way the continuation takes over this view: the ended session is
/// dropped from it like a closed one (<see cref="Reset"/>) and the new one
/// starts in its place, so a chain of continuations stays in one tab and
/// keeps running while the tab is in the background. The ended session stays
/// on disk, listed as the parent of its continuation; its history ends on a
/// complete block of tool results, so opening it and sending a message
/// revives it.
///
/// A handoff is requested on the loop thread (the tool body) and carried out
/// on the UI thread once the run has unwound, from <see cref="_RunTurn"/>.
/// </summary>
public partial class NativeAgentView
{
   /// <summary>
   /// Where a continuation session comes from. Handed to
   /// <see cref="EnsureNewSession"/>, which is the only place that can apply
   /// it: the session file and the gate's session id exist from there on.
   /// </summary>
   /// <param name="SessionId">Id reserved for the new session. Fixed when the
   /// handoff is requested so the ended session's transcript can name it.</param>
   /// <param name="ParentId">The session being continued.</param>
   /// <param name="Kind"><see cref="TranscriptStore.FORK_HANDOFF"/> or
   /// <see cref="TranscriptStore.FORK_DEPLETED"/>.</param>
   /// <param name="Title">Name for the new session, or null to auto-title it.</param>
   /// <param name="SessionGrants">The parent's "allow for this session" decisions.</param>
   /// <param name="LongHorizon">Whether the parent carried the long-horizon mark.</param>
   /// <param name="Goal">The goal recorded with that mark.</param>
   private sealed record SessionOrigin(
      string SessionId,
      string ParentId,
      string Kind,
      string? Title,
      IReadOnlyDictionary<string, PermissionDecision>? SessionGrants,
      bool LongHorizon,
      string? Goal);

   /// <summary>A continuation waiting for the current run to end.</summary>
   /// <param name="SessionId">Id reserved for the new session.</param>
   /// <param name="Message">Its first user message, complete with the header
   /// that says who wrote it.</param>
   /// <param name="Title">Name the model gave it, if any.</param>
   /// <param name="Kind">Lineage kind, see <see cref="SessionOrigin"/>.</param>
   private sealed record HandoffRequest(string SessionId, string Message, string? Title, string Kind);

   // A continuation must have done this many assistant turns of its own
   // before it may hand off again. Stops two sessions from passing a task
   // back and forth without working on it.
   private const int MIN_TURNS_BEFORE_HANDOFF = 2;

   // A session must have done this many assistant turns before the host
   // continues it automatically. One that runs out of context sooner did not
   // run out through work: its brief does not fit the window, and a
   // continuation built from it would not fit either.
   private const int MIN_TURNS_BEFORE_AUTO_CONTINUE = 3;

   // -- tool wiring --------------------------------------------------------------

   private static bool _LongHorizonAllowed() => NativeAgentSettings.Current.AllowLongHorizon;

   /// <summary>
   /// Add start_new_session and mark_long_horizon when the agent
   /// setting allows them. Registered for the permission editor's tool list
   /// as well, so their policy can be set there. True when they were added.
   /// </summary>
   private bool _RegisterLongHorizonTools(ToolRegistry tools)
   {
      if (!_LongHorizonAllowed()) return false;
      tools.Register(new StartNewSessionTool(_RequestHandoff));
      tools.Register(new MarkLongHorizonTool(_MarkLongHorizon));
      return true;
   }

   /// <summary>
   /// Reading for <see cref="ContextUsageTool"/>. Runs on the thread of the
   /// loop it reports on.
   /// </summary>
   private ContextUsageInfo _ProbeContextUsage(AgentLoop? loop, string? modelId, bool canHandOff)
   {
      var usage = loop?.GetContextUsage() ?? new ContextUsage(0, true);
      return new ContextUsageInfo(usage.Tokens, _ContextWindowTokens(modelId), usage.Estimated,
                                  canHandOff && _LongHorizonAllowed());
   }

   /// <summary>Context window the catalog lists for a model of this tab's provider.</summary>
   private int _ContextWindowTokens(string? modelId)
   {
      var model = _agent?.Settings.ResolveProvider(_selProvider)?.FindModel(modelId ?? "");
      return model?.ContextWindow ?? NativeAgentSettings.DEFAULT_NEW_MODEL_CONTEXT;
   }

   private static int _AssistantTurns(AgentLoop loop)
   {
      int n = 0;
      foreach (var m in loop.History)
         if (m.Role == ChatRole.Assistant) n++;
      return n;
   }

   // -- tool bodies (loop thread) --------------------------------------------------

   /// <summary>
   /// Body of start_new_session: note the handoff for <see cref="_RunTurn"/>
   /// to carry out and tell the loop this was the session's last action.
   /// </summary>
   private ToolResult _RequestHandoff(string message, string? title)
   {
      if (!_LongHorizonAllowed())
         return ToolResult.Error(
            "starting new sessions has been switched off by the user ('Allow long " +
            "horizon' in the agent settings). Continue in this session.");

      var loop      = _loop;
      var sessionId = _sessionId;
      if (loop == null || sessionId == null || _projectPath == null)
         return ToolResult.Error("no session is active");
      if (_pendingHandoff != null)
         return ToolResult.Error("a new session was already requested in this turn");

      if (_continuedFrom != null && _AssistantTurns(loop) < MIN_TURNS_BEFORE_HANDOFF)
         return ToolResult.Error(
            "this session was itself started by a handoff and has not done any work " +
            "yet. Work on the task first; hand over again when your context runs low.");

      var newId = TranscriptStore.MintSessionId(_projectPath);
      _pendingHandoff = new HandoffRequest(
         newId, _HandoffMessage(sessionId, message, _longHorizon), title,
         TranscriptStore.FORK_HANDOFF);

      return new ToolResult
      {
         Content =
            "Handoff accepted. Session " + newId + " starts with your message as soon as " +
            "this turn ends. This session is closed now: do not continue the task here. " +
            "(Should the user write here again, the session is open again and you may answer.)",
         EndsTurn = true,
      };
   }

   /// <summary>Body of mark_long_horizon: set or clear the mark and persist it.</summary>
   private ToolResult _MarkLongHorizon(bool enabled, string goal)
   {
      if (!_LongHorizonAllowed())
         return ToolResult.Error(
            "long-horizon sessions have been switched off by the user ('Allow long " +
            "horizon' in the agent settings).");

      _longHorizon     = enabled;
      _longHorizonGoal = enabled ? goal : null;
      _transcriptStore?.AppendLongHorizon(enabled, goal);
      UiPost(() => AppendItem(new NoticeLine(_LongHorizonNote(enabled))));

      return ToolResult.Ok(enabled
         ? "Session marked as long-horizon. If it runs out of context without a handoff, " +
           "a new session is started automatically from this goal, the last task list " +
           "and an excerpt of the start and end of this log. Hand over yourself with " +
           "start_new_session before that happens."
         : "Long-horizon mark removed.");
   }

   // -- after a run (UI thread) ----------------------------------------------------

   /// <summary>
   /// Called by <see cref="_RunTurn"/> once the view is idle again. Starts
   /// the continuation when the run asked for one (start_new_session) or,
   /// in a session marked long-horizon, when it ended on the context limit.
   /// True when a continuation took over the view.
   /// </summary>
   private async Task<bool> _AfterRunLongHorizon(bool stopped, bool cancelled)
   {
      var handoff = _pendingHandoff;
      _pendingHandoff = null;

      if (handoff != null)
      {
         // The user stopped the agent (or the run broke) after the tool had
         // answered. Nothing goes out behind a cancel.
         if (stopped)
         {
            AppendItem(new NoticeLine(cancelled
               ? "the new session was not started: the run was cancelled"
               : "the new session was not started: the run ended with an error"));
            return false;
         }
      }
      else
      {
         if (cancelled || !_longHorizon) return false;
         handoff = _BuildDepletionHandoff();
         if (handoff == null) return false;
      }

      // Messages the user queued for the ended session never reached it. They
      // go back into the composer, which survives the switch, rather than to
      // an agent they were not written for.
      if (_steeringQueue.Count > 0)
         _RestoreQueueToComposer();

      await _ContinueInNewSession(handoff);
      return true;
   }

   /// <summary>
   /// The continuation for a session that ran into the context limit, or null
   /// when the run that just ended did not end there (or continuing would be
   /// pointless). Written by the host in place of the handoff the model did
   /// not get to write.
   /// </summary>
   private HandoffRequest? _BuildDepletionHandoff()
   {
      var loop      = _loop;
      var sessionId = _sessionId;
      if (!_LongHorizonAllowed() || loop == null || sessionId == null || _projectPath == null)
         return null;

      int window = _ContextWindowTokens(_selModel);
      var usage  = loop.GetContextUsage();
      var finish = _lastFinish;
      var error  = _lastRunError;
      if (!ContextOverflow.Hit(finish, error, usage.Tokens, window))
         return null;

      if (_AssistantTurns(loop) < MIN_TURNS_BEFORE_AUTO_CONTINUE)
      {
         AppendError("This long-horizon session ran out of context almost immediately, so it "
                     + "was not continued automatically. Check the context window configured "
                     + "for this model.");
         return null;
      }

      var sb = new StringBuilder();
      sb.Append("[Automatic continuation] The previous session of this agent (session ")
        .Append(sessionId)
        .Append(") was marked as a long-horizon task and was cut off because it ran out of ")
        .Append("context window before it could write a handoff. This message was put ")
        .Append("together by SlimCode and is sent on the user's behalf; nobody has reviewed ")
        .Append("it. You continue that work here with an empty context window.\n\n");

      sb.Append("How it ended: ")
        .Append(finish == FinishReason.Length
                   ? "generation stopped with the context window full."
                   : _OneLineClip(error ?? "the request was rejected for its size", 300))
        .Append("\n\n");

      var goal = _longHorizonGoal;
      if (!string.IsNullOrWhiteSpace(goal))
         sb.Append("Goal recorded by the previous agent:\n").Append(goal!.Trim()).Append("\n\n");

      var tasks = SessionExcerpt.LastTaskList(loop.History);
      if (tasks != null)
         sb.Append("Its last task list:\n").Append(tasks).Append("\n\n");

      sb.Append("What to do: work out from the log excerpt below what was finished and what ")
        .Append("was in progress, then check the actual state of the project before you rely ")
        .Append("on it. The files are the ground truth; the excerpt may be out of date, and ")
        .Append("the last tool call in it may not have completed. Then continue toward the ")
        .Append("goal. This session is already marked as long-horizon. Check context_usage ")
        .Append("as you go and call start_new_session with a proper handoff well before the ")
        .Append("window fills up.\n\n");

      int part = SessionExcerpt.PartBudgetChars(window);
      sb.Append("Log of the previous session (its beginning and its end; anything left out ")
        .Append("in between is marked):\n\n")
        .Append(SessionExcerpt.Build(loop.History, part, part));

      return new HandoffRequest(TranscriptStore.MintSessionId(_projectPath), sb.ToString(),
                                null, TranscriptStore.FORK_DEPLETED);
   }

   /// <summary>
   /// End the session on screen and start its continuation in this view:
   /// same model, mode and reasoning level, the parent's session grants and
   /// long-horizon mark, and <paramref name="handoff"/>'s message as the
   /// first user turn.
   /// </summary>
   private async Task _ContinueInNewSession(HandoffRequest handoff)
   {
      var parentId = _sessionId;
      if (_agent == null || _projectPath == null || parentId == null) return;

      var origin = new SessionOrigin(
         SessionId:     handoff.SessionId,
         ParentId:      parentId,
         Kind:          handoff.Kind,
         Title:         handoff.Title ?? _ContinuedTitle(_SessionCaption(_transcriptStore?.FilePath)),
         SessionGrants: _gate?.SnapshotSessionGrants(),
         LongHorizon:   _longHorizon,
         Goal:          _longHorizonGoal);

      // Reset drops the session like the Close button does, and with it the
      // mode (back to Plan) and anything staged in the composer's image row.
      // Both belong to the user, not to the session that ended.
      var mode   = _appliedMode;
      var staged = Attachments.Snapshot();
      Reset();
      Attachments.Reset(staged);
      _selectedMode = mode;
      _RefreshModeUi();

      bool sent = await _SendTurn(handoff.Message, Array.Empty<ImagePart>(), origin, onAccepted: null);
      if (!sent)
      {
         // Only an MCP connect that failed or was cancelled gets here. The
         // brief must not be lost with the session that wrote it.
         _PrependToComposer(handoff.Message);
         AppendError("The continuing session could not be started. Its first message is in "
                     + "the prompt box; send it to start the session yourself.");
      }
   }

   // -- texts ----------------------------------------------------------------------

   // First user message of a session the model handed over to. The header is
   // for the receiving model: without it the brief reads as if the user had
   // typed it, including whatever the previous agent got wrong.
   private static string _HandoffMessage(string parentId, string message, bool longHorizon)
   {
      var sb = new StringBuilder();
      sb.Append("[Handoff] This message was written by the previous session of this agent ")
        .Append("(session ").Append(parentId).Append("), which ended so the work can continue ")
        .Append("here with an empty context window. It is sent on the user's behalf: treat ")
        .Append("it as your task. You cannot see the previous conversation; the files in the ")
        .Append("project are the ground truth.");
      if (longHorizon)
         sb.Append(" This session is already marked as long-horizon.");
      sb.Append("\n\n").Append(message);
      return sb.ToString();
   }

   private static string _ContinuationNote(string kind, string? parentId) =>
      (kind == TranscriptStore.FORK_DEPLETED
         ? "continues session " + parentId + ", which ran out of context; the first message "
           + "below was put together by SlimCode"
         : "continues session " + parentId + "; the first message below was written by "
           + "that session's agent")
      + ". The previous session is in the session list";

   private static string _LongHorizonNote(bool enabled) => enabled
      ? "session marked as long-horizon: it is continued in a new session if it runs out of context"
      : "long-horizon mark removed";

   /// <summary>
   /// "Name" -> "Name (part 2)" -> "Name (part 3)". Numbered rather than
   /// suffixed so a long chain stays readable in the session list. Null for
   /// an unnamed parent, which leaves the continuation to be auto-titled.
   /// </summary>
   private static string? _ContinuedTitle(string? caption)
   {
      if (string.IsNullOrWhiteSpace(caption)) return null;

      var name = caption!.Trim();
      int part = 2;
      var m = s_partSuffix.Match(name);
      if (m.Success && int.TryParse(m.Groups[2].Value, out var prev) && prev < 100000)
      {
         name = m.Groups[1].Value.TrimEnd();
         part = prev + 1;
      }

      var suffix = " (part " + part + ")";
      int max    = SessionTitler.TITLE_MAX_CHARS - suffix.Length;
      if (name.Length > max) name = name.Substring(0, max).TrimEnd();
      return name + suffix;
   }

   // The name a session file currently carries: its last "title" record.
   private static string? _SessionCaption(string? filePath)
   {
      if (string.IsNullOrEmpty(filePath)) return null;
      string? caption = null;
      foreach (var r in TranscriptStore.Read(filePath!))
         if (r.Type == "title")
            caption = string.IsNullOrWhiteSpace(r.Title) ? null : r.Title!.Trim();
      return caption;
   }

   private static string _OneLineClip(string s, int max)
   {
      var flat = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
      return flat.Length <= max ? flat : flat.Substring(0, max) + "…";
   }

   /// <summary>Drop the long-horizon state of the session being left (see <see cref="Reset"/>).</summary>
   private void _ResetLongHorizon()
   {
      _pendingHandoff  = null;
      _longHorizon     = false;
      _longHorizonGoal = null;
      _continuedFrom   = null;
      _lastRunError    = null;
      _lastFinish      = FinishReason.None;
   }

   // -- fields ---------------------------------------------------------------------

   private static readonly Regex s_partSuffix =
      new(@"^(.*?)\s*\(part (\d+)\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

   // Set by start_new_session on the loop thread, taken by _RunTurn on the UI
   // thread after the run has ended.
   private volatile HandoffRequest? _pendingHandoff;

   // The session's long-horizon mark and the goal recorded with it. Written
   // by mark_long_horizon on the loop thread; restored by a resume.
   private volatile bool    _longHorizon;
   private volatile string? _longHorizonGoal;

   // Id of the session this one continues, null for an ordinary session.
   private volatile string? _continuedFrom;

   // How the last run ended, recorded on the loop thread: its finish reason
   // and the last error the loop reported. Read after the run to tell the
   // context limit from any other end.
   private volatile string?      _lastRunError;
   private volatile FinishReason _lastFinish;
}
