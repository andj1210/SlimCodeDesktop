// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SlimCodeDesktop.Agents.Native.Permissions;

namespace SlimCodeDesktop.Agents.Native.Tools;

/// <summary>
/// Reads the full log of a recent project command run (build / test). Each
/// command result names its log (<c>#7</c>); this tool lists the kept logs or
/// reads one by tail, head, line range or regex.
///
/// Only the logs of the calling project are reachable - see
/// <see cref="CommandLogStore"/>. Every read is clamped to
/// <see cref="MAX_LINES"/> lines and <see cref="MAX_CHARS"/> characters, and
/// says so in a bracketed line whenever only part of the log is shown.
/// Read-only, so categorized as <see cref="ToolCategory.Read"/>.
/// </summary>
public sealed class CommandLogTool : ITool
{
   public const string NAME = "command_log";

   public const int MAX_LINES      = 500;
   public const int MAX_CHARS      = 32 * 1024;
   public const int MAX_LINE_CHARS = 500;
   public const int DEFAULT_LINES  = 50;
   public const int MAX_CONTEXT    = 5;

   private static readonly TimeSpan REGEX_TIMEOUT = TimeSpan.FromSeconds(2);

   public string Name => NAME;

   public string Description =>
      "Read the full log of a recent build/test run. Every build/test result names its " +
      "log number (e.g. #7). Call without 'log' to list the kept logs. Modes: tail " +
      "(default), head, range (from + n), grep (regex, case-insensitive). Output lines " +
      "are prefixed with their line number.";

   public ToolCategory Category => ToolCategory.Read;

   public string ParametersJsonSchema => SCHEMA;

   public string ArgsPreview(JsonElement arguments) => ToolPreview.DefaultPreview(arguments);

   public Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx)
   {
      var store = CommandLogStore.For(ctx.ProjectRoot);

      if (!_TryGetLogId(args, out int id, out string? idError))
         return Task.FromResult(ToolResult.Error(idError!));
      if (id <= 0)
         return Task.FromResult(ToolResult.Ok(_List(store)));

      var log = store.Get(id);
      if (log == null)
         return Task.FromResult(ToolResult.Error(
            "log #" + id + " is not available (only the last " + CommandLogStore.MAX_LOGS_PER_PROJECT +
            " runs of this project are kept, and not across app restarts).\n" + _List(store)));

      // Line window: the whole log, or one step's output.
      int lo = 0, hi = log.Lines.Length;   // [lo, hi)
      string scope = "";
      if (args.TryGetProperty("step", out var stepEl) && stepEl.ValueKind != JsonValueKind.Null)
      {
         int si = _FindStep(log, stepEl);
         if (si < 0)
            return Task.FromResult(ToolResult.Error(
               "no step " + stepEl.ToString() + " in log #" + id + ". Steps: " + _StepNames(log)));
         var st = log.Steps[si];
         lo    = st.FirstLine;
         hi    = st.FirstLine + st.LineCount;
         scope = ", step " + (si + 1) + " \"" + st.Name + "\"";
      }

      string mode = args.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String
         ? m.GetString()!.Trim().ToLowerInvariant()
         : "tail";
      int n = _Int(args, "n", DEFAULT_LINES, 1, MAX_LINES);

      var sb = new StringBuilder();
      sb.Append(_Header(log)).Append(scope).Append("]\n");

      switch (mode)
      {
         case "tail":
            _AppendRange(sb, log, Math.Max(lo, hi - n), hi, lo, hi, fromEnd: true);
            break;
         case "head":
            _AppendRange(sb, log, lo, Math.Min(hi, lo + n), lo, hi, fromEnd: false);
            break;
         case "range":
         {
            int from = _Int(args, "from", 0, 0, int.MaxValue);
            if (from < 1)
               return Task.FromResult(ToolResult.Error("'from' (1-based line number) is required for mode range"));
            int start = Math.Clamp(from - 1, lo, hi);
            _AppendRange(sb, log, start, Math.Min(hi, start + n), lo, hi, fromEnd: false);
            break;
         }
         case "grep":
         {
            string? pattern = args.TryGetProperty("pattern", out var p) && p.ValueKind == JsonValueKind.String
               ? p.GetString()
               : null;
            if (string.IsNullOrEmpty(pattern))
               return Task.FromResult(ToolResult.Error("'pattern' is required for mode grep"));
            Regex rx;
            try
            {
               rx = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, REGEX_TIMEOUT);
            }
            catch (ArgumentException ex)
            {
               return Task.FromResult(ToolResult.Error("invalid regex: " + ex.Message));
            }
            int context = _Int(args, "context", 0, 0, MAX_CONTEXT);
            try
            {
               _AppendGrep(sb, log, rx, n, context, lo, hi);
            }
            catch (RegexMatchTimeoutException)
            {
               return Task.FromResult(ToolResult.Error("regex took too long; use a simpler pattern"));
            }
            break;
         }
         default:
            return Task.FromResult(ToolResult.Error("unknown mode '" + mode + "' (tail, head, range, grep)"));
      }

      return Task.FromResult(ToolResult.Ok(sb.ToString().TrimEnd('\n')));
   }

   // -- formatting -------------------------------------------------------------

   private static string _List(CommandLogStore store)
   {
      var logs = store.List();
      if (logs.Count == 0)
         return "No command logs kept for this project yet. Run build or test first.";

      var sb = new StringBuilder("Command logs of this project (newest first):\n");
      foreach (var l in logs)
      {
         sb.Append("  #").Append(l.Id)
           .Append("  ").Append(l.Command)
           .Append("  ").Append(l.Finished.ToString("HH:mm:ss", CultureInfo.InvariantCulture))
           .Append("  ").Append(_Outcome(l))
           .Append("  ").Append(l.Lines.Length).Append(" lines")
           .Append("  ").Append(l.WarningLines).Append(" warning / ").Append(l.ErrorLines).Append(" error lines\n");
      }
      return sb.ToString().TrimEnd('\n');
   }

   private static string _Header(CommandLog log) =>
      "[log #" + log.Id + ", " + log.Command + ", " +
      log.Finished.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ", " + _Outcome(log) +
      ", " + log.Lines.Length + " lines";

   private static string _Outcome(CommandLog log) =>
      log.Success
         ? "ok"
         : "FAILED at step " + (log.FailedStep + 1) + "/" + log.TotalSteps;

   private static string _StepNames(CommandLog log)
   {
      var parts = new List<string>();
      for (int i = 0; i < log.Steps.Count; i++)
         parts.Add((i + 1) + " \"" + log.Steps[i].Name + "\"");
      return string.Join(", ", parts);
   }

   // Lines [start, end) of the window [lo, hi). The char budget may stop it
   // early; from the end it then keeps the LAST lines, as a tail should.
   private static void _AppendRange(StringBuilder sb, CommandLog log, int start, int end,
                                    int lo, int hi, bool fromEnd)
   {
      if (start >= end)
      {
         sb.Append(hi > lo ? "[no lines in that range; the window has lines " + (lo + 1) + "-" + hi + "]"
                           : "[no output]");
         return;
      }

      var picked = new List<string>();
      int chars = 0;
      if (fromEnd)
      {
         for (int i = end - 1; i >= start; i--)
         {
            var t = _Fmt(i, log.Lines[i], ':');
            if (chars + t.Length > MAX_CHARS && picked.Count > 0) { start = i + 1; break; }
            picked.Add(t);
            chars += t.Length + 1;
         }
         picked.Reverse();
      }
      else
      {
         for (int i = start; i < end; i++)
         {
            var t = _Fmt(i, log.Lines[i], ':');
            if (chars + t.Length > MAX_CHARS && picked.Count > 0) { end = i; break; }
            picked.Add(t);
            chars += t.Length + 1;
         }
      }

      bool partial = start > lo || end < hi;
      string notice = "[showing lines " + (start + 1) + "-" + end + " of " + (lo + 1) + "-" + hi +
                      "; use tail/head/range/grep for more]";
      if (partial && fromEnd) sb.Append(notice).Append('\n');
      foreach (var t in picked) sb.Append(t).Append('\n');
      if (partial && !fromEnd) sb.Append(notice).Append('\n');
   }

   // Matching lines as "N: text", context lines as "N- text", groups that do
   // not touch separated by "--" (grep style). n caps the matches.
   private static void _AppendGrep(StringBuilder sb, CommandLog log, Regex rx, int maxMatches,
                                   int context, int lo, int hi)
   {
      int matches = 0, shown = 0, chars = 0, lastEmitted = -1;
      bool cut = false;

      for (int i = lo; i < hi; i++)
      {
         if (!rx.IsMatch(log.Lines[i])) continue;
         matches++;
         if (cut || shown >= maxMatches) { cut = true; continue; }

         int from = Math.Max(Math.Max(lo, i - context), lastEmitted + 1);
         int to   = Math.Min(hi - 1, i + context);

         var block = new StringBuilder();
         if (lastEmitted >= 0 && from > lastEmitted + 1) block.Append("--\n");
         for (int k = from; k <= to; k++)
         {
            // A later match inside this block's trailing context still gets ':'.
            char mark = k == i || (k > i && rx.IsMatch(log.Lines[k])) ? ':' : '-';
            block.Append(_Fmt(k, log.Lines[k], mark)).Append('\n');
         }

         if (chars + block.Length > MAX_CHARS && shown > 0) { cut = true; continue; }
         sb.Append(block);
         chars += block.Length;
         shown++;
         lastEmitted = to;
         // Matches swallowed by this block's trailing context are shown already.
         for (int k = i + 1; k <= to; k++)
         {
            if (rx.IsMatch(log.Lines[k])) { matches++; shown++; }
         }
         i = to;
      }

      if (matches == 0)
         sb.Append("[no matching lines]");
      else if (cut)
         sb.Append("[showing ").Append(shown).Append(" of ").Append(matches)
           .Append(" matching lines; raise n (max ").Append(MAX_LINES)
           .Append("), narrow the pattern, or use range]");
      else
         sb.Append("[").Append(matches).Append(" matching line(s)]");
   }

   private static string _Fmt(int index, string line, char mark)
   {
      var text = line.Length > MAX_LINE_CHARS ? line.Substring(0, MAX_LINE_CHARS) + " [...]" : line;
      return (index + 1).ToString(CultureInfo.InvariantCulture) + mark + " " + text;
   }

   // -- argument parsing -------------------------------------------------------

   // Accepts 7, "7" or "#7". Absent / null means "list" (id 0).
   private static bool _TryGetLogId(JsonElement args, out int id, out string? error)
   {
      id = 0; error = null;
      if (!args.TryGetProperty("log", out var el) || el.ValueKind == JsonValueKind.Null)
         return true;
      if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out id) && id > 0)
         return true;
      if (el.ValueKind == JsonValueKind.String)
      {
         var s = el.GetString()!.Trim().TrimStart('#');
         if (s.Length == 0) return true;
         if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0)
            return true;
      }
      error = "'log' must be a log number such as 7 (from a build/test result)";
      return false;
   }

   // Step by 1-based number or by name (case-insensitive).
   private static int _FindStep(CommandLog log, JsonElement el)
   {
      if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int num))
         return num >= 1 && num <= log.Steps.Count ? num - 1 : -1;
      if (el.ValueKind != JsonValueKind.String) return -1;

      var s = el.GetString()!.Trim();
      if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out num))
         return num >= 1 && num <= log.Steps.Count ? num - 1 : -1;
      for (int i = 0; i < log.Steps.Count; i++)
         if (string.Equals(log.Steps[i].Name, s, StringComparison.OrdinalIgnoreCase)) return i;
      return -1;
   }

   private static int _Int(JsonElement args, string name, int def, int min, int max)
   {
      if (!args.TryGetProperty(name, out var el)) return def;
      int v;
      if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out v)) return Math.Clamp(v, min, max);
      if (el.ValueKind == JsonValueKind.String &&
          int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
         return Math.Clamp(v, min, max);
      return def;
   }

   private const string SCHEMA = """
   {
      "type": "object",
      "properties": {
         "log":     { "type": "integer", "description": "Log number from a build/test result, e.g. 7 for #7. Omit to list the kept logs." },
         "step":    { "type": "string", "description": "Limit to one step: 1-based number or step name. Default: the whole run." },
         "mode":    { "type": "string", "enum": ["tail", "head", "range", "grep"], "description": "Default tail." },
         "n":       { "type": "integer", "description": "Lines for tail/head/range, max matches for grep. Default 50, max 500." },
         "from":    { "type": "integer", "description": "range: 1-based first line." },
         "pattern": { "type": "string", "description": "grep: .NET regex, case-insensitive." },
         "context": { "type": "integer", "description": "grep: lines before/after each match, 0-5. Default 0." }
      },
      "additionalProperties": false
   }
   """;
}
