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
using SlimCodeDesktop.Agents.Native.Tools;
using Xunit;

namespace SlimCodeDesktop.Tests;

/// <summary>
/// Tests for user steering: messages queued in
/// <see cref="AgentLoop.SteeringQueue"/> while a run is in flight are
/// injected after a complete block of tool results and before the next LLM
/// request, never between an assistant's tool_calls and their results.
///
/// Driven by a scripted <see cref="ILlmClient"/>, so no network is involved.
/// The fake records a copy of each request's messages: the loop hands over
/// its live history list, which keeps growing after the call.
/// </summary>
public sealed class SteeringQueueTests
{
   // -- injection point ------------------------------------------------------

   [Fact]
   public async Task QueuedDuringTool_InjectedAfterResult_BeforeNextRequest()
   {
      var queue = new UserMessageQueue();
      var tool  = new HookTool("probe", () => queue.Enqueue(new QueuedUserMessage("steer left", null)));
      var llm   = new ScriptedClient(
         _ToolCalls(("c1", "probe")),
         _Answer("ok"));
      var loop  = _Loop(llm, queue, tool);

      var injected = new List<ChatMessage>();
      loop.UserMessageInjected += injected.Add;

      await loop.RunAsync("go", null, CancellationToken.None);

      Assert.Equal(2, llm.Requests.Count);
      var second = llm.Requests[1];
      // system, user "go", assistant(tool_calls), tool, user "steer left"
      Assert.Equal(ChatRole.Assistant, second[^3].Role);
      Assert.Equal(ChatRole.Tool,      second[^2].Role);
      Assert.Equal("c1",               second[^2].ToolCallId);
      Assert.Equal(ChatRole.User,      second[^1].Role);
      Assert.Equal("steer left",       second[^1].Content);

      Assert.Single(injected);
      Assert.Equal(0, queue.Count);
   }

   [Fact]
   public async Task QueuedDuringFirstOfTwoCalls_WaitsForTheWholeResultBlock()
   {
      var queue = new UserMessageQueue();
      var first = new HookTool("first", () => queue.Enqueue(new QueuedUserMessage("wait", null)));
      var second = new HookTool("second", null);
      var llm   = new ScriptedClient(
         _ToolCalls(("c1", "first"), ("c2", "second")),
         _Answer("done"));
      var loop  = _Loop(llm, queue, first, second);

      await loop.RunAsync("go", null, CancellationToken.None);

      var req = llm.Requests[1];
      Assert.Equal(ChatRole.Assistant, req[^4].Role);
      Assert.Equal(2, req[^4].ToolCalls!.Count);
      Assert.Equal("c1", req[^3].ToolCallId);
      Assert.Equal("c2", req[^2].ToolCallId);
      Assert.Equal(ChatRole.User, req[^1].Role);
      Assert.Equal("wait", req[^1].Content);
   }

   [Fact]
   public async Task Injected_IsReportedToPersistence_InHistoryOrder()
   {
      var queue = new UserMessageQueue();
      var tool  = new HookTool("probe", () =>
      {
         queue.Enqueue(new QueuedUserMessage("one", null));
         queue.Enqueue(new QueuedUserMessage("two", null));
      });
      var llm   = new ScriptedClient(_ToolCalls(("c1", "probe")), _Answer("ok"));
      var loop  = _Loop(llm, queue, tool);

      var persisted = new List<ChatMessage>();
      loop.MessageAdded += persisted.Add;

      await loop.RunAsync("go", null, CancellationToken.None);

      // user, assistant, tool, user, user, assistant — exactly the history tail.
      var roles = persisted.ConvertAll(m => m.Role);
      Assert.Equal(new[]
      {
         ChatRole.User, ChatRole.Assistant, ChatRole.Tool,
         ChatRole.User, ChatRole.User, ChatRole.Assistant,
      }, roles);
      Assert.Equal("one", persisted[3].Content);
      Assert.Equal("two", persisted[4].Content);
      Assert.Equal(loop.History[^3], persisted[3]);
   }

   [Fact]
   public async Task QueuedImages_RideOnTheInjectedTurn()
   {
      var queue = new UserMessageQueue();
      var img   = new ImagePart();
      var tool  = new HookTool("probe", () => queue.Enqueue(new QueuedUserMessage("", new[] { img })));
      var llm   = new ScriptedClient(_ToolCalls(("c1", "probe")), _Answer("ok"));
      var loop  = _Loop(llm, queue, tool);

      await loop.RunAsync("go", null, CancellationToken.None);

      var last = llm.Requests[1][^1];
      Assert.Equal(ChatRole.User, last.Role);
      Assert.NotNull(last.Images);
      Assert.Same(img, Assert.Single(last.Images!));
   }

   // -- run that ends without another request --------------------------------

   [Fact]
   public async Task QueuedDuringFinalAnswer_StaysQueued_ThenRunQueuedStartsNextRun()
   {
      var queue = new UserMessageQueue();
      var llm   = new ScriptedClient(_Answer("first answer"), _Answer("second answer"));
      // Lands while the model is streaming its final answer: no safe point
      // remains in this run.
      llm.OnRequest = n => { if (n == 0) queue.Enqueue(new QueuedUserMessage("also this", null)); };
      var loop  = _Loop(llm, queue);

      await loop.RunAsync("go", null, CancellationToken.None);
      Assert.Single(llm.Requests);
      Assert.Equal(1, queue.Count);

      bool ran = await loop.RunQueuedAsync(CancellationToken.None);

      Assert.True(ran);
      Assert.Equal(2, llm.Requests.Count);
      var req = llm.Requests[1];
      Assert.Equal(ChatRole.Assistant, req[^2].Role);
      Assert.Equal("first answer",     req[^2].Content);
      Assert.Equal(ChatRole.User,      req[^1].Role);
      Assert.Equal("also this",        req[^1].Content);
      Assert.Equal(0, queue.Count);
   }

   [Fact]
   public async Task RunQueued_EmptyQueue_SendsNothing()
   {
      var queue = new UserMessageQueue();
      var llm   = new ScriptedClient(_Answer("never"));
      var loop  = _Loop(llm, queue);
      int completed = 0;
      loop.TurnCompleted += _ => completed++;

      bool ran = await loop.RunQueuedAsync(CancellationToken.None);

      Assert.False(ran);
      Assert.Empty(llm.Requests);
      Assert.Equal(0, completed);
   }

   // -- cancel / no queue ----------------------------------------------------

   [Fact]
   public async Task CancelDuringTool_LeavesQueueForTheHost()
   {
      var queue = new UserMessageQueue();
      using var cts = new CancellationTokenSource();
      var tool  = new HookTool("probe", () =>
      {
         queue.Enqueue(new QueuedUserMessage("keep me", null));
         cts.Cancel();
      });
      var llm   = new ScriptedClient(_ToolCalls(("c1", "probe")), _Answer("never"));
      var loop  = _Loop(llm, queue, tool);

      await loop.RunAsync("go", null, cts.Token);

      Assert.Single(llm.Requests);
      Assert.Equal(1, queue.Count);
      Assert.DoesNotContain(loop.History, m => m.Content == "keep me");
   }

   [Fact]
   public async Task NoQueue_LoopBehavesAsBefore()
   {
      var tool = new HookTool("probe", null);
      var llm  = new ScriptedClient(_ToolCalls(("c1", "probe")), _Answer("ok"));
      var loop = _Loop(llm, null, tool);

      await loop.RunAsync("go", null, CancellationToken.None);

      Assert.Equal(ChatRole.Tool, llm.Requests[1][^1].Role);
   }

   // -- queue ----------------------------------------------------------------

   [Fact]
   public void TryRemove_AfterTakeAll_Fails()
   {
      var queue = new UserMessageQueue();
      var msg   = new QueuedUserMessage("x", null);
      queue.Enqueue(msg);

      Assert.Single(queue.TakeAll());
      Assert.False(queue.TryRemove(msg.Id, out _));
      Assert.Empty(queue.TakeAll());
   }

   [Fact]
   public void TryRemove_RemovesOnlyThatMessage()
   {
      var queue = new UserMessageQueue();
      var a = new QueuedUserMessage("same", null);
      var b = new QueuedUserMessage("same", null);
      queue.Enqueue(a);
      queue.Enqueue(b);

      Assert.True(queue.TryRemove(a.Id, out var removed));
      Assert.Same(a, removed);
      Assert.Same(b, Assert.Single(queue.Snapshot()));
   }

   // -- helpers --------------------------------------------------------------

   private static AgentLoop _Loop(ILlmClient llm, UserMessageQueue? queue, params ITool[] tools)
   {
      var reg = new ToolRegistry();
      foreach (var t in tools) reg.Register(t);
      var ctx  = new ToolContext(Path.GetTempPath(), CancellationToken.None);
      var loop = new AgentLoop(llm, reg, ctx, "test-model", "system");
      loop.SteeringQueue = queue;
      return loop;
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

      /// <summary>Called mid-stream with the request's index.</summary>
      public Action<int>? OnRequest { get; set; }

      public async IAsyncEnumerable<LlmDelta> StreamAsync(
         LlmRequest request, [EnumeratorCancellation] CancellationToken cancel)
      {
         int n = Requests.Count;
         Requests.Add(new List<ChatMessage>(request.Messages));
         if (n >= _script.Length)
            throw new InvalidOperationException("unscripted request #" + n);

         await Task.Yield();
         OnRequest?.Invoke(n);
         foreach (var d in _script[n])
            yield return d;
      }

      private readonly LlmDelta[][] _script;
   }

   /// <summary>Takes one optional argument-free action when it runs.</summary>
   private sealed class HookTool : ITool
   {
      public HookTool(string name, Action? onExecute)
      {
         Name       = name;
         _onExecute = onExecute;
      }

      public string       Name        { get; }
      public string       Description => "test tool";
      public ToolCategory Category    => ToolCategory.Read;
      public string       ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{}}";

      public string ArgsPreview(JsonElement arguments) => "";

      public Task<ToolResult> ExecuteAsync(JsonElement arguments, ToolContext ctx)
      {
         _onExecute?.Invoke();
         return Task.FromResult(ToolResult.Ok(Name + " ran"));
      }

      private readonly Action? _onExecute;
   }
}
