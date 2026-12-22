// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Ajsw.Agentic.Llm.OpenAi;

namespace Ajsw.Agentic.Llm.Discovery;

/// <summary>Lists the models an OpenAI-compatible server offers (<c>/v1/models</c>).</summary>
public static class ModelLister
{
   /// <summary>
   /// One-shot fetch of the server's <c>/v1/models</c> list. Returns the
   /// raw model ids in the order the server reports them. Most local
   /// servers (llama.cpp, llama-swap, vLLM) implement this endpoint;
   /// cloud providers (OpenAI, OpenRouter) do too. Throws on transport
   /// or HTTP errors so the caller can show a clear failure in the UI.
   /// </summary>
   public static async Task<IReadOnlyList<string>> ListModelsAsync(
      string baseUrl,
      string? apiKey,
      CancellationToken cancel,
      HttpClient? http = null)
   {
      if (string.IsNullOrWhiteSpace(baseUrl))
         throw new ArgumentException("baseUrl required", nameof(baseUrl));

      var url = baseUrl.TrimEnd('/') + "/v1/models";
      var ownsHttp = http == null;
      http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

      try
      {
         using var req = new HttpRequestMessage(HttpMethod.Get, url);
         if (!string.IsNullOrEmpty(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

         using var resp = await http.SendAsync(req, cancel).ConfigureAwait(false);
         if (!resp.IsSuccessStatusCode)
         {
            var body = await OpenAiCompatClient.SafeReadBody(resp).ConfigureAwait(false);
            throw new HttpRequestException("GET /v1/models → " + (int)resp.StatusCode + ": " + body);
         }

         var json = await resp.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
         var doc  = JsonSerializer.Deserialize<OaModelsResponse>(json, s_jsonOpts);

         var ids = new List<string>();
         if (doc?.Data != null)
         {
            foreach (var m in doc.Data)
            {
               if (!string.IsNullOrWhiteSpace(m.Id))
                  ids.Add(m.Id);
            }
         }
         return ids;
      }
      finally
      {
         if (ownsHttp)
         {
            try { http.Dispose(); } catch { }
         }
      }
   }

   private sealed class OaModelsResponse
   {
      [JsonPropertyName("data")] public List<OaModelEntry>? Data { get; set; }
   }

   private sealed class OaModelEntry
   {
      [JsonPropertyName("id")] public string? Id { get; set; }
   }

   // -- fields ---------------------------------------------------------------

   private static readonly JsonSerializerOptions s_jsonOpts = new()
   {
      DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
      PropertyNameCaseInsensitive = true,
   };
}
