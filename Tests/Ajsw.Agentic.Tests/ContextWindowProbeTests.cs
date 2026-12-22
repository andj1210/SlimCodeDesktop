// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using Ajsw.Agentic.Llm.Discovery;
using Ajsw.Agentic.Llm.OpenAi;
using Xunit;

namespace Ajsw.Agentic.Tests;

/// <summary>
/// <see cref="ContextWindowProbe.ParseContextWindow"/> against the /v1/models
/// shapes llama-swap and llama-server return.
/// </summary>
public sealed class ContextWindowProbeTests
{
   // llama-swap: n_ctx only on the loaded model, next to meta.llamaswap.
   private const string LLAMA_SWAP = """
      {
        "object": "list",
        "data": [
          { "id": "unsloth/qwen4-35B-A3B-Q3", "object": "model", "owned_by": "llama-swap",
            "meta": { "llamaswap": { "type": "model" } },
            "status": { "value": "unloaded" } },
          { "id": "unsloth/qwen4-35B-A3B-Q4", "object": "model", "owned_by": "llama-swap",
            "architecture": { "input_modalities": ["text"], "modality": "text->text",
                              "output_modalities": ["text"],
                              "context_length": 393216, "context_window": 393216 },
            "meta": { "llamaswap": { "type": "model", "upstream": "openai-compatible" },
                      "n_ctx": 393216 },
            "status": { "value": "loaded" } }
        ]
      }
      """;

   // llama-server: the id is the model path, repeated in aliases; n_ctx_train
   // sits right next to n_ctx and must not be taken for it.
   private const string LLAMA_SERVER = """
      {
        "models": [ { "name": "k:/llm/Qwen3.5-4B-Q8_0.gguf", "model": "k:/llm/Qwen3.5-4B-Q8_0.gguf" } ],
        "object": "list",
        "data": [
          { "id": "k:/llm/Qwen3.5-4B-Q8_0.gguf",
            "aliases": ["k:/llm/Qwen3.5-4B-Q8_0.gguf", "qwen-small"],
            "object": "model", "owned_by": "llamacpp",
            "meta": { "vocab_type": 2, "n_vocab": 248320, "n_ctx": 65536,
                      "n_ctx_train": 262144, "n_embd": 2560 } }
        ]
      }
      """;

   [Fact]
   public void LlamaSwap_LoadedModel_ReadsMetaNCtx()
   {
      Assert.Equal(393216, ContextWindowProbe.ParseContextWindow(LLAMA_SWAP, "unsloth/qwen4-35B-A3B-Q4"));
   }

   [Fact]
   public void LlamaSwap_UnloadedModel_IsNull()
   {
      Assert.Null(ContextWindowProbe.ParseContextWindow(LLAMA_SWAP, "unsloth/qwen4-35B-A3B-Q3"));
   }

   [Fact]
   public void LlamaServer_ReadsNCtx_NotNCtxTrain()
   {
      Assert.Equal(65536, ContextWindowProbe.ParseContextWindow(LLAMA_SERVER, "k:/llm/Qwen3.5-4B-Q8_0.gguf"));
   }

   [Fact]
   public void MatchesAnAlias_AndIgnoresCase()
   {
      Assert.Equal(65536, ContextWindowProbe.ParseContextWindow(LLAMA_SERVER, "QWEN-small"));
      Assert.Equal(393216, ContextWindowProbe.ParseContextWindow(LLAMA_SWAP, "UNSLOTH/qwen4-35b-a3b-q4"));
   }

   [Fact]
   public void UnknownModel_IsNull()
   {
      Assert.Null(ContextWindowProbe.ParseContextWindow(LLAMA_SWAP, "other-model"));
   }

   [Theory]
   [InlineData("")]
   [InlineData("not json")]
   [InlineData("[]")]
   [InlineData("{\"data\": {}}")]
   [InlineData("{\"data\": [{\"id\": \"m\", \"meta\": {\"n_ctx\": \"65536\"}}]}")]
   [InlineData("{\"data\": [{\"id\": \"m\", \"meta\": {\"n_ctx\": 0}}]}")]
   [InlineData("{\"data\": [{\"id\": \"m\", \"meta\": {\"n_ctx\": 99999999999}}]}")]
   [InlineData("{\"data\": [{\"id\": \"m\", \"context_length\": 8192}]}")]
   public void UnusableResponses_AreNull(string json)
   {
      Assert.Null(ContextWindowProbe.ParseContextWindow(json, "m"));
   }
}
