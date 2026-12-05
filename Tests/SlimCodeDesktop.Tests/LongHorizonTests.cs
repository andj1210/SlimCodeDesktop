// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SlimCodeDesktop.Agents.Native;
using SlimCodeDesktop.Agents.Native.Llm;
using SlimCodeDesktop.Agents.Native.Permissions;
using SlimCodeDesktop.Agents.Native.Sessions;
using SlimCodeDesktop.Agents.Native.Tools;
using Xunit;

namespace SlimCodeDesktop.Tests;

/// <summary>
/// Tests for the pieces long-horizon sessions are built from that need no
/// UI: a tool result that ends the run (<see cref="ToolResult.EndsTurn"/>),
/// the loop's context-size reading, the context_usage and start_new_session
/// tools, overflow detection and the log excerpt handed to a continuation.
/// </summary>
public sealed class LongHorizonTests
{
   // -- EndsTurn -------------------------------------------------------------

   [Fact]
   public async Task EndsTurn_StopsAfterTheToolBlock_WithoutAnotherRequest()
   {
      var llm  = new ScriptedClient(_ToolCalls(("c1", "final"), ("c2", "other")));
      var loop = _Loop(llm, new ResultTool("final", new ToolResult { Content = "bye", EndsTurn = true }),
                            new ResultTool("other", ToolResult.Ok("ran")));

      FinishReason? finish = null;
      string? error = null;
      loop.TurnCompleted += f => finish = f;
      loop.Error         += e => error  = e;

      await loop.RunAsync("go", null, CancellationToken.None);

      // One request only, and the call behind the final one still got its
      // result: the history must stay valid for a later user message.
      Assert.Single(llm.Requests);
      Assert.Equal(FinishReason.Stop, finish);
      Assert.Null(error);
      Assert.Equal(ChatRole.Tool, loop.History[^2].Role);
      Assert.Equal("c1",          loop.History[^2].ToolCallId);
      Assert.Equal(ChatRole.Tool, loop.History[^1].Role);
      Assert.Equal("c2",          loop.History[^1].ToolCallId);
   }

   [Fact]
   public async Task EndsTurn_OnAnErrorResult_IsIgnored()
   {
      var llm  = new ScriptedClient(_ToolCalls(("c1", "final")), _Answer("carrying on"));
      var loop = _Loop(llm, new ResultTool("final",
         new ToolResult { IsError = true, Content = "ERROR: refused", EndsTurn = true }));

      await loop.RunAsync("go", null, CancellationToken.None);

      Assert.Equal(2, llm.Requests.Count);
      Assert.Equal("carrying on", loop.History[^1].Content);
   }

   [Fact]
   public async Task EndedSession_ContinuesOnTheNextUserMessage()
   {
      var llm  = new ScriptedClient(_ToolCalls(("c1", "final")), _Answer("back again"));
      var loop = _Loop(llm, new ResultTool("final", new ToolResult { Content = "bye", EndsTurn = true }));

      await loop.RunAsync("go", null, CancellationToken.None);
      await loop.RunAsync("one more thing", null, CancellationToken.None);

      var second = llm.Requests[1];
      Assert.Equal(ChatRole.Tool, second[^2].Role);
      Assert.Equal(ChatRole.User, second[^1].Role);
      Assert.Equal("back again",  loop.History[^1].Content);
   }

   // -- context usage --------------------------------------------------------

   [Fact]
   public void ContextUsage_BeforeAnyReport_IsAnEstimate()
   {
      var loop = _Loop(new ScriptedClient());

      var usage = loop.GetContextUsage();

      Assert.True(usage.Estimated);
      Assert.True(usage.Tokens > 0);   // the system prompt
   }

   [Fact]
   public async Task ContextUsage_AfterAReport_IsPromptPlusCompletion()
   {
      var llm = new ScriptedClient(new[]
      {
         LlmDelta.Text("done"),
         LlmDelta.FromUsage(new LlmUsage { PromptTokens = 1000, CompletionTokens = 200 }),
         LlmDelta.FromFinish(FinishReason.Stop),
      });
      var loop = _Loop(llm);

      await loop.RunAsync("go", null, CancellationToken.None);
      var usage = loop.GetContextUsage();

      Assert.False(usage.Estimated);
      Assert.Equal(1200, usage.Tokens);
   }

   [Fact]
   public async Task ContextUsageTool_ReportsFillAndAdvisesWhenLow()
   {
      var tool = new ContextUsageTool(() => new ContextUsageInfo(9000, 10000, false, true));

      var result = await tool.ExecuteAsync(_Args("{}"), _Ctx());

      Assert.False(result.IsError);
      Assert.Contains("9,000 of 10,000 tokens (90%)", result.Content);
      Assert.Contains("1,000 tokens left", result.Content);
      Assert.Contains("start_new_session", result.Content);
   }

   [Fact]
   public void ContextUsageTool_WithRoomLeft_GivesNoAdvice()
   {
      var text = ContextUsageTool.Format(new ContextUsageInfo(1000, 10000, false, true));

      Assert.Contains("(10%)", text);
      Assert.DoesNotContain("start_new_session", text);
   }

   [Fact]
   public void ContextUsageTool_WithoutHandoff_DoesNotNameIt()
   {
      var text = ContextUsageTool.Format(new ContextUsageInfo(9000, 10000, false, false));

      Assert.Contains("running low", text);
      Assert.DoesNotContain("start_new_session", text);
   }

   // -- tools ----------------------------------------------------------------

   [Fact]
   public async Task StartNewSession_WithoutMessage_IsRefusedBeforeTheHost()
   {
      bool asked = false;
      var tool = new StartNewSessionTool((_, _) => { asked = true; return ToolResult.Ok(""); });

      var result = await tool.ExecuteAsync(_Args("{\"message\":\"  \"}"), _Ctx());

      Assert.True(result.IsError);
      Assert.False(asked);
   }

   [Fact]
   public async Task StartNewSession_PassesMessageAndTitle()
   {
      string? message = null, title = "unset";
      var tool = new StartNewSessionTool((m, t) =>
      {
         message = m;
         title   = t;
         return new ToolResult { Content = "ok", EndsTurn = true };
      });

      var result = await tool.ExecuteAsync(_Args("{\"message\":\" finish the port \"}"), _Ctx());

      Assert.True(result.EndsTurn);
      Assert.Equal("finish the port", message);
      Assert.Null(title);
   }

   [Fact]
   public async Task MarkLongHorizon_NeedsAGoalUnlessClearing()
   {
      var calls = new List<(bool Enabled, string Goal)>();
      var tool  = new MarkLongHorizonTool((e, g) => { calls.Add((e, g)); return ToolResult.Ok(""); });

      var refused = await tool.ExecuteAsync(_Args("{}"), _Ctx());
      await tool.ExecuteAsync(_Args("{\"goal\":\"port it\"}"), _Ctx());
      await tool.ExecuteAsync(_Args("{\"enabled\":false}"), _Ctx());

      Assert.True(refused.IsError);
      Assert.Equal(2, calls.Count);
      Assert.Equal((true, "port it"), calls[0]);
      Assert.Equal((false, ""),       calls[1]);
   }

   // -- overflow detection ---------------------------------------------------

   [Theory]
   [InlineData("HTTP 400: {\"error\":{\"message\":\"the request exceeds the available context size\"}}")]
   [InlineData("HTTP 400: This model's maximum context length is 8192 tokens.")]
   [InlineData("HTTP 400: {\"error\":{\"code\":\"context_length_exceeded\"}}")]
   public void Overflow_RecognizedByItsWording(string error)
   {
      Assert.True(ContextOverflow.Hit(FinishReason.Error, error, usedTokens: 10, windowTokens: 1000));
   }

   [Fact]
   public void Overflow_UnknownRejection_NeedsAFullWindow()
   {
      const string ERROR = "HTTP 500: something went wrong";

      Assert.False(ContextOverflow.Hit(FinishReason.Error, ERROR, 500, 1000));
      Assert.True (ContextOverflow.Hit(FinishReason.Error, ERROR, 950, 1000));
   }

   [Fact]
   public void Overflow_TransportFailureOrCancel_IsNotOne()
   {
      Assert.False(ContextOverflow.Hit(FinishReason.Error, "Connection refused", 990, 1000));
      Assert.False(ContextOverflow.Hit(FinishReason.Error, "cancelled", 990, 1000));
      Assert.False(ContextOverflow.Hit(FinishReason.Stop, null, 990, 1000));
   }

   [Fact]
   public void Overflow_LengthFinish_CountsOnlyWhenTheWindowIsFull()
   {
      Assert.False(ContextOverflow.Hit(FinishReason.Length, null, 300, 1000));
      Assert.True (ContextOverflow.Hit(FinishReason.Length, null, 980, 1000));
   }

   // -- excerpt --------------------------------------------------------------

   [Fact]
   public void Excerpt_ShortLog_IsKeptWhole_WithoutTheSystemPrompt()
   {
      var history = new List<ChatMessage>
      {
         new() { Role = ChatRole.System, Content = "SYSTEM PROMPT" },
         new() { Role = ChatRole.User,   Content = "port the parser" },
         new() { Role = ChatRole.Assistant, Content = "on it",
                 ToolCalls = new List<ToolCall> { new() { Id = "c1", Name = "read_file", ArgumentsJson = "{\"path\":\"a.cs\"}" } } },
         new() { Role = ChatRole.Tool, ToolCallId = "c1", Content = "class A {}" },
      };

      var text = SessionExcerpt.Build(history, 10000, 10000);

      Assert.DoesNotContain("SYSTEM PROMPT", text);
      Assert.Contains("[user]\nport the parser", text);
      Assert.Contains("call read_file {\"path\":\"a.cs\"}", text);
      Assert.Contains("[result of read_file]\nclass A {}", text);
      Assert.DoesNotContain("omitted", text);
   }

   [Fact]
   public void Excerpt_LongLog_KeepsHeadAndTail_AndCountsTheGap()
   {
      var history = new List<ChatMessage> { new() { Role = ChatRole.System, Content = "sys" } };
      for (int i = 0; i < 40; i++)
         history.Add(new ChatMessage { Role = ChatRole.User, Content = "message " + i + " " + new string('x', 100) });

      var text = SessionExcerpt.Build(history, 400, 400);

      Assert.Contains("message 0 ", text);
      Assert.Contains("message 39 ", text);
      Assert.DoesNotContain("message 20 ", text);
      Assert.Contains("messages omitted", text);
      Assert.True(text.Length < 1500);
   }

   [Fact]
   public void Excerpt_OversizedMessage_IsClippedInTheMiddle()
   {
      var body = "START" + new string('x', 3 * SessionExcerpt.ENTRY_MAX_CHARS) + "END";
      var history = new List<ChatMessage>
      {
         new() { Role = ChatRole.System, Content = "sys" },
         new() { Role = ChatRole.User,   Content = body },
      };

      var text = SessionExcerpt.Build(history, 100000, 100000);

      Assert.Contains("START", text);
      Assert.EndsWith("END", text);
      Assert.Contains("characters omitted", text);
      Assert.True(text.Length < SessionExcerpt.ENTRY_MAX_CHARS + 200);
   }

   [Fact]
   public void LastTaskList_TakesTheMostRecentCall()
   {
      var history = new List<ChatMessage>
      {
         _TaskCall("{\"tasks\":[{\"text\":\"old\",\"status\":\"pending\"}]}"),
         _TaskCall("{\"tasks\":[{\"text\":\"parse\",\"status\":\"completed\"},{\"text\":\"emit\",\"status\":\"in_progress\"}]}"),
      };

      Assert.Equal("- [completed] parse\n- [in_progress] emit", SessionExcerpt.LastTaskList(history));
      Assert.Null(SessionExcerpt.LastTaskList(new List<ChatMessage>()));
   }

   // -- helpers --------------------------------------------------------------

   private static ChatMessage _TaskCall(string args) => new()
   {
      Role      = ChatRole.Assistant,
      ToolCalls = new List<ToolCall> { new() { Id = "t", Name = "set_tasks", ArgumentsJson = args } },
   };

   private static JsonElement _Args(string json)
   {
      using var doc = JsonDocument.Parse(json);
      return doc.RootElement.Clone();
   }

   private static ToolContext _Ctx() => new(Path.GetTempPath(), CancellationToken.None);

   private static AgentLoop _Loop(ILlmClient llm, params ITool[] tools)
   {
      var reg = new ToolRegistry();
      foreach (var t in tools) reg.Register(t);
      return new AgentLoop(llm, reg, _Ctx(), "test-model", "system");
   }

   private static LlmDelta[] _Answer(string text) => new[]
   {
      LlmDelta.Text(text),
      LlmDelta.FromFinish(FinishReason.Stop),
   };

   private static LlmDelta[] _ToolCalls(params (string Id, string Name)[] calls)
   {
      var deltas = new List<LlmDelta>();
      for (int i = 0; i < calls.Length; i++)
      {
         deltas.Add(LlmDelta.ToolStart(i, calls[i].Id, calls[i].Name));
         deltas.Add(LlmDelta.ToolArgs(i, "{}"));
      }
      deltas.Add(LlmDelta.FromFinish(FinishReason.ToolCalls));
      return deltas.ToArray();
   }

   /// <summary>Plays one scripted response per request, in order.</summary>
   private sealed class ScriptedClient : ILlmClient
   {
      public ScriptedClient(params LlmDelta[][] script) => _script = script;

      /// <summary>Copies of each request's messages, in call order.</summary>
      public List<List<ChatMessage>> Requests { get; } = new();

      public async IAsyncEnumerable<LlmDelta> StreamAsync(
         LlmRequest request, [EnumeratorCancellation] CancellationToken cancel)
      {
         int n = Requests.Count;
         Requests.Add(new List<ChatMessage>(request.Messages));
         if (n >= _script.Length)
            throw new InvalidOperationException("unscripted request #" + n);

         await Task.Yield();
         foreach (var d in _script[n])
            yield return d;
      }

      private readonly LlmDelta[][] _script;
   }

   /// <summary>Answers every call with one fixed result.</summary>
   private sealed class ResultTool : ITool
   {
      public ResultTool(string name, ToolResult result)
      {
         Name    = name;
         _result = result;
      }

      public string       Name        { get; }
      public string       Description => "test tool";
      public ToolCategory Category    => ToolCategory.Read;
      public string       ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{}}";

      public string ArgsPreview(JsonElement arguments) => "";

      public Task<ToolResult> ExecuteAsync(JsonElement arguments, ToolContext ctx) =>
         Task.FromResult(_result);

      private readonly ToolResult _result;
   }
}
