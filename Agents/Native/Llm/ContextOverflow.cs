// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;

namespace SlimCodeDesktop.Agents.Native.Llm;

/// <summary>
/// Decides whether a run ended because the conversation no longer fits the
/// model's context window. There is no wire-level signal for that: servers
/// reject the request with an HTTP error whose wording is their own, or stop
/// generating with finish reason "length" once the window is full. Both are
/// read here together with how full the window was.
/// </summary>
public static class ContextOverflow
{
   /// <summary>
   /// Fill from which a rejected request counts as an overflow even when the
   /// error text is not recognized. Below 1.0 because the catalog's window
   /// and the server's real one rarely agree to the token.
   /// </summary>
   public const double REJECTED_FILL = 0.9;

   /// <summary>
   /// Fill from which a "length" finish counts as the window running out
   /// rather than as the per-turn output cap (Max Tokens) being hit.
   /// </summary>
   public const double LENGTH_FILL = 0.9;

   /// <summary>
   /// True when an error text reads like a server refusing a prompt for its
   /// size. Covers llama.cpp ("exceeds the available context size",
   /// "exceed_context_size_error"), OpenAI-style ("context_length_exceeded",
   /// "maximum context length") and the common paraphrases.
   /// </summary>
   public static bool LooksLikeOverflow(string? error)
   {
      if (string.IsNullOrEmpty(error)) return false;
      foreach (var marker in s_markers)
         if (error.Contains(marker, StringComparison.OrdinalIgnoreCase))
            return true;
      return false;
   }

   /// <summary>
   /// True when a run that ended with <paramref name="finish"/> hit the
   /// context limit.
   /// </summary>
   /// <param name="finish">How the run ended.</param>
   /// <param name="error">Last error the loop reported, if any.</param>
   /// <param name="usedTokens">Size of the conversation when it ended.</param>
   /// <param name="windowTokens">Configured context window; 0 = unknown.</param>
   public static bool Hit(FinishReason finish, string? error, int usedTokens, int windowTokens)
   {
      double fill = windowTokens > 0 ? usedTokens / (double)windowTokens : 0;
      switch (finish)
      {
         case FinishReason.Error:
            if (LooksLikeOverflow(error)) return true;
            // An HTTP rejection with wording we do not know, on a window that
            // is all but full. A transport failure (no status) is not one.
            return error != null && error.StartsWith("HTTP ", StringComparison.Ordinal)
                   && fill >= REJECTED_FILL;
         case FinishReason.Length:
            return fill >= LENGTH_FILL;
         default:
            return false;
      }
   }

   private static readonly string[] s_markers =
   {
      "context size",
      "context length",
      "context window",
      "context_length",
      "exceed_context",
      "maximum context",
      "too many tokens",
      "prompt is too long",
      "input is too long",
   };
}
