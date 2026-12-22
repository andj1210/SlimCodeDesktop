// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Ajsw.Agentic.Chat;

namespace Ajsw.Agentic.LongHorizon;

/// <summary>
/// Renders a conversation as a plain-text log and cuts it down to its
/// beginning and its end. Used to brief the session that continues a
/// long-horizon session which ran out of context: that session never got to
/// write a handoff, so the start (what was asked, the plan) and the end (what
/// it was doing when it stopped) of its log are the best account there is.
///
/// Pure text in, text out; no I/O.
/// </summary>
public static class SessionExcerpt
{
   /// <summary>
   /// Share of the model's context window each of the two parts (head, tail)
   /// may take in the continuing session.
   /// </summary>
   public const double PART_WINDOW_SHARE = 0.10;

   /// <summary>
   /// Characters budgeted per token when turning <see cref="PART_WINDOW_SHARE"/>
   /// into a text length. On the low side of what code and prose tokenize
   /// to, so the excerpt stays under its share rather than over it.
   /// </summary>
   public const double CHARS_PER_TOKEN = 3.0;

   /// <summary>
   /// Longest a single message may be in the log. A whole file read back by
   /// a tool would otherwise use up a part's budget on its own.
   /// </summary>
   public const int ENTRY_MAX_CHARS = 2400;

   /// <summary>Longest a tool call's arguments may be in the log.</summary>
   public const int ARGS_MAX_CHARS = 600;

   /// <summary>Text length one part may have for a given context window.</summary>
   public static int PartBudgetChars(int windowTokens) =>
      (int)Math.Max(2000, windowTokens * PART_WINDOW_SHARE * CHARS_PER_TOKEN);

   /// <summary>
   /// The log of <paramref name="history"/>, whole when it fits into
   /// <paramref name="headChars"/> + <paramref name="tailChars"/>, otherwise
   /// its first and last messages with a marker stating how many were left
   /// out between them. The session's opening system prompt is never part of
   /// it: the continuing session has its own.
   /// </summary>
   public static string Build(IReadOnlyList<ChatMessage> history, int headChars, int tailChars)
   {
      var entries = _Render(history);
      if (entries.Count == 0) return "(the previous session's log is empty)";

      long total = 0;
      foreach (var e in entries) total += e.Length;
      if (total <= (long)headChars + tailChars)
         return string.Join("\n\n", entries);

      // Whole messages only, and at least one on each side, so neither part
      // can come out empty because its first message alone is over budget.
      int head = 0, used = 0;
      while (head < entries.Count && (head == 0 || used + entries[head].Length <= headChars))
         used += entries[head++].Length;

      int tail = entries.Count;
      used = 0;
      while (tail > head && (tail == entries.Count || used + entries[tail - 1].Length <= tailChars))
         used += entries[--tail].Length;

      var sb = new StringBuilder();
      for (int i = 0; i < head; i++)
         sb.Append(entries[i]).Append("\n\n");
      int omitted = tail - head;
      if (omitted > 0)
         sb.Append("[... ").Append(omitted).Append(omitted == 1 ? " message" : " messages")
           .Append(" omitted ...]\n\n");
      for (int i = tail; i < entries.Count; i++)
      {
         sb.Append(entries[i]);
         if (i < entries.Count - 1) sb.Append("\n\n");
      }
      return sb.ToString();
   }

   /// <summary>
   /// The task list as the most recent <c>set_tasks</c> call left it, one
   /// line per task, or null when the session never set one.
   /// </summary>
   public static string? LastTaskList(IReadOnlyList<ChatMessage> history)
   {
      for (int i = history.Count - 1; i >= 0; i--)
      {
         var m = history[i];
         if (m.Role != ChatRole.Assistant || m.ToolCalls == null) continue;
         for (int c = m.ToolCalls.Count - 1; c >= 0; c--)
         {
            if (!string.Equals(m.ToolCalls[c].Name, "set_tasks", StringComparison.OrdinalIgnoreCase))
               continue;
            return _FormatTasks(m.ToolCalls[c].ArgumentsJson);
         }
      }
      return null;
   }

   // -- private methods ---------------------------------------------------------

   private static List<string> _Render(IReadOnlyList<ChatMessage> history)
   {
      var entries   = new List<string>(history.Count);
      var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);

      for (int i = 0; i < history.Count; i++)
      {
         var m = history[i];
         switch (m.Role)
         {
            case ChatRole.System:
               if (i == 0) continue;   // the session's own system prompt
               entries.Add("[system]\n" + _Clip(m.Content, ENTRY_MAX_CHARS));
               break;

            case ChatRole.User:
            {
               int images = m.Images?.Count ?? 0;
               var text   = _Clip(m.Content, ENTRY_MAX_CHARS);
               if (images > 0 && !m.IsToolImages)
                  text += "\n(" + images + (images == 1 ? " image" : " images") + " attached)";
               entries.Add((m.IsToolImages ? "[tool images]\n" : "[user]\n") + text);
               break;
            }

            case ChatRole.Assistant:
            {
               var sb = new StringBuilder("[assistant]");
               if (!string.IsNullOrWhiteSpace(m.Content))
                  sb.Append('\n').Append(_Clip(m.Content, ENTRY_MAX_CHARS));
               if (m.ToolCalls != null)
               {
                  foreach (var c in m.ToolCalls)
                  {
                     toolNames[c.Id] = c.Name;
                     sb.Append("\ncall ").Append(c.Name).Append(' ')
                       .Append(_Clip(_OneLine(c.ArgumentsJson), ARGS_MAX_CHARS));
                  }
               }
               if (sb.Length == "[assistant]".Length) continue;   // reasoning only
               entries.Add(sb.ToString());
               break;
            }

            case ChatRole.Tool:
            {
               string name = m.ToolCallId != null && toolNames.TryGetValue(m.ToolCallId, out var n)
                                ? n : "tool";
               entries.Add("[result of " + name + (m.IsError ? ", failed]\n" : "]\n")
                           + _Clip(m.Content, ENTRY_MAX_CHARS));
               break;
            }
         }
      }
      return entries;
   }

   // Keeps the start and the end of an over-long text: the end of a tool
   // result (a build log's last lines) is usually what was acted on.
   private static string _Clip(string? text, int max)
   {
      text ??= "";
      if (text.Length <= max) return text;
      int keepHead = max * 2 / 3;
      int keepTail = max - keepHead;
      return text.Substring(0, keepHead)
             + "\n[... " + (text.Length - max) + " characters omitted ...]\n"
             + text.Substring(text.Length - keepTail);
   }

   private static string _OneLine(string s) =>
      (s ?? "").Replace('\n', ' ').Replace('\r', ' ');

   private static string? _FormatTasks(string argsJson)
   {
      try
      {
         using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
         if (!doc.RootElement.TryGetProperty("tasks", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;

         var sb = new StringBuilder();
         foreach (var el in arr.EnumerateArray())
         {
            if (el.ValueKind != JsonValueKind.Object) continue;
            string text = el.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
                             ? (t.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(text)) continue;
            string status = el.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String
                               ? (s.GetString() ?? "pending") : "pending";
            if (sb.Length > 0) sb.Append('\n');
            sb.Append("- [").Append(status).Append("] ").Append(text.Trim());
         }
         return sb.Length > 0 ? sb.ToString() : null;
      }
      catch (JsonException)
      {
         return null;
      }
   }
}
