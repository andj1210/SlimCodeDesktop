// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ajsw.Agentic.Llm.Discovery;

/// <summary>
/// Reads the context size a server actually runs a model with from its
/// <c>/v1/models</c> answer (llama.cpp / llama-swap <c>meta.n_ctx</c>).
/// The host decides when to ask and what to do with the answer.
/// </summary>
public static class ContextWindowProbe
{
   /// <summary>
   /// The context size the server runs <paramref name="modelId"/> with, read
   /// from <c>/v1/models</c>, or null when it is not reported. llama-server
   /// always reports it; llama-swap only while the model is loaded. Never
   /// throws: any transport, HTTP or parse failure is null as well.
   /// </summary>
   public static async Task<int?> TryGetContextWindowAsync(
      string baseUrl,
      string? apiKey,
      string modelId,
      CancellationToken cancel)
   {
      if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(modelId))
         return null;

      try
      {
         using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(CONTEXT_PROBE_TIMEOUT_SEC) };
         using var req  = new HttpRequestMessage(HttpMethod.Get, baseUrl.TrimEnd('/') + "/v1/models");
         if (!string.IsNullOrEmpty(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

         using var resp = await http.SendAsync(req, cancel).ConfigureAwait(false);
         if (!resp.IsSuccessStatusCode)
            return null;
         var json = await resp.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
         return ParseContextWindow(json, modelId);
      }
      catch
      {
         return null;
      }
   }

   /// <summary>
   /// Pick <c>meta.n_ctx</c> of the <c>data[]</c> entry whose <c>id</c> or one
   /// of its <c>aliases</c> is <paramref name="modelId"/> (case ignored).
   /// llama.cpp and llama-swap both put it there. Deliberately not
   /// <c>n_ctx_train</c>: that is what the model was trained for, not what the
   /// server was started with. Null when absent, not positive or unparsable.
   /// </summary>
   public static int? ParseContextWindow(string? json, string modelId)
   {
      if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(modelId))
         return null;

      try
      {
         using var doc = JsonDocument.Parse(json);
         if (doc.RootElement.ValueKind != JsonValueKind.Object
             || !doc.RootElement.TryGetProperty("data", out var data)
             || data.ValueKind != JsonValueKind.Array)
            return null;

         foreach (var entry in data.EnumerateArray())
         {
            if (entry.ValueKind != JsonValueKind.Object || !_EntryMatches(entry, modelId))
               continue;
            if (entry.TryGetProperty("meta", out var meta)
                && meta.ValueKind == JsonValueKind.Object
                && meta.TryGetProperty("n_ctx", out var nCtx)
                && nCtx.ValueKind == JsonValueKind.Number
                && nCtx.TryGetInt32(out var value)
                && value > 0)
               return value;
            return null;
         }
         return null;
      }
      catch (JsonException)
      {
         return null;
      }
   }

   private static bool _EntryMatches(JsonElement entry, string modelId)
   {
      if (entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
          && string.Equals(id.GetString(), modelId, StringComparison.OrdinalIgnoreCase))
         return true;

      if (entry.TryGetProperty("aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array)
      {
         foreach (var a in aliases.EnumerateArray())
         {
            if (a.ValueKind == JsonValueKind.String
                && string.Equals(a.GetString(), modelId, StringComparison.OrdinalIgnoreCase))
               return true;
         }
      }
      return false;
   }

   // -- fields ---------------------------------------------------------------

   /// <summary>Upper bound for the context-size lookup; it must never linger.</summary>
   private const int CONTEXT_PROBE_TIMEOUT_SEC = 3;
}
