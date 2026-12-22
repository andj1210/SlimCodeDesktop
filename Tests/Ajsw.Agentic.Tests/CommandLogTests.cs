// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Ajsw.Agentic.Tools;
using Ajsw.Agentic.Tools.Context;
using Ajsw.Agentic.Tools.Shell;
using Xunit;

namespace Ajsw.Agentic.Tests;

/// <summary>
/// Tests for <see cref="CommandLogStore"/> and <see cref="CommandLogTool"/>.
/// The store is process-global, so every test uses its own fake project root
/// (never created on disk) and cannot see another test's logs.
/// </summary>
public sealed class CommandLogTests
{
   // -- store: isolation and numbering -----------------------------------------

   [Fact]
   public void Ids_ArePerProject()
   {
      var a = CommandLogStore.For(_NewRoot());
      var b = CommandLogStore.For(_NewRoot());

      Assert.Equal(1, _Add(a, "x").Id);
      Assert.Equal(2, _Add(a, "x").Id);
      Assert.Equal(1, _Add(b, "x").Id);
   }

   [Fact]
   public void OtherProject_CannotReadLog()
   {
      var rootA = _NewRoot();
      var rootB = _NewRoot();
      _Add(CommandLogStore.For(rootA), "secret line");

      var r = _Run(rootB, "{\"log\":1}");

      Assert.True(r.IsError);
      Assert.DoesNotContain("secret", r.Content);
      Assert.Contains("No command logs", r.Content);
   }

   [Fact]
   public void SameProject_TrailingSeparator_SharesStore()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), "hello");

      Assert.Single(CommandLogStore.For(root + Path.DirectorySeparatorChar).List());
   }

   [Fact]
   public void Root_CaseSensitivity_FollowsPlatform()
   {
      var root = _NewRoot();
      var upper = CommandLogStore.For(root.ToUpperInvariant());
      var lower = CommandLogStore.For(root.ToLowerInvariant());

      if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
         Assert.Same(upper, lower);
      else
         Assert.NotSame(upper, lower);
   }

   [Fact]
   public void OldestLogs_AreDropped_PastPerProjectLimit()
   {
      var store = CommandLogStore.For(_NewRoot());
      for (int i = 0; i < CommandLogStore.MAX_LOGS_PER_PROJECT + 3; i++)
         _Add(store, "run " + i);

      var list = store.List();
      Assert.Equal(CommandLogStore.MAX_LOGS_PER_PROJECT, list.Count);
      Assert.Equal(CommandLogStore.MAX_LOGS_PER_PROJECT + 3, list[0].Id);   // newest first
      Assert.Null(store.Get(1));
   }

   // -- store: content ---------------------------------------------------------

   [Fact]
   public void Steps_AreJoined_WithHeaders_AndCounts()
   {
      var store = CommandLogStore.For(_NewRoot());
      var log = store.Add("build", new[]
      {
         new CommandLogStepInput("Setup", "setup.cmd", "0", true, false, "ok\r\n"),
         new CommandLogStepInput("Build", "build.cmd", "1", false, false,
                                 "a.cs(1): warning CS1\nb.cs(2): error CS2\ndone"),
      }, failedStep: 1, totalSteps: 3);

      Assert.False(log.Success);
      Assert.Equal(6, log.Lines.Length);   // 2 headers + 1 + 3
      Assert.StartsWith("==== step 1/3 \"Setup\"", log.Lines[0]);
      Assert.Equal("ok", log.Lines[1]);
      Assert.StartsWith("==== step 2/3 \"Build\"", log.Lines[2]);
      Assert.Equal(3, log.Steps[1].FirstLine);
      Assert.Equal(3, log.Steps[1].LineCount);
      Assert.Equal(1, log.WarningLines);
      Assert.Equal(1, log.ErrorLines);
   }

   [Fact]
   public void WarnAsError_IsNotCountedAsError()
   {
      var log = _Add(CommandLogStore.For(_NewRoot()), "cl /warnaserror x.cpp");

      Assert.Equal(0, log.ErrorLines);
   }

   // -- tool -------------------------------------------------------------------

   [Fact]
   public void NoLog_ListsLogs()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), "x");

      var r = _Run(root, "{}");

      Assert.False(r.IsError);
      Assert.Contains("#1  build", r.Content);
   }

   [Fact]
   public void Tail_Default_ShowsLast50_WithNotice()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), _Lines(200));

      var r = _Run(root, "{\"log\":1}");

      Assert.False(r.IsError);
      Assert.Contains("[showing lines 152-201 of 1-201", r.Content);
      Assert.Contains("201: line 200", r.Content);
      Assert.DoesNotContain("151: ", r.Content);
   }

   [Fact]
   public void Head_And_Range_UseLineNumbers()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), _Lines(100));

      var head  = _Run(root, "{\"log\":1,\"mode\":\"head\",\"n\":3}");
      var range = _Run(root, "{\"log\":\"#1\",\"mode\":\"range\",\"from\":50,\"n\":2}");

      Assert.Contains("1: ==== step 1/1", head.Content);
      Assert.Contains("3: line 2", head.Content);
      Assert.Contains("50: line 49", range.Content);
      Assert.Contains("51: line 50", range.Content);
      Assert.DoesNotContain("52: ", range.Content);
   }

   [Fact]
   public void Range_WithoutFrom_IsError()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), "x");

      Assert.True(_Run(root, "{\"log\":1,\"mode\":\"range\"}").IsError);
   }

   [Fact]
   public void Grep_FindsMatches_WithContext()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), "a\nb\nfoo.cs(3): Error CS1\nc\nd\ne\nf\nwarning X\ng");

      var r = _Run(root, "{\"log\":1,\"mode\":\"grep\",\"pattern\":\"error|warning\",\"context\":1}");

      Assert.Contains("3- b", r.Content);
      Assert.Contains("4: foo.cs(3): Error CS1", r.Content);
      Assert.Contains("5- c", r.Content);
      Assert.Contains("--", r.Content);
      Assert.Contains("9: warning X", r.Content);
      Assert.Contains("[2 matching line(s)]", r.Content);
   }

   [Fact]
   public void Grep_CapsMatches()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), _Lines(30));

      var r = _Run(root, "{\"log\":1,\"mode\":\"grep\",\"pattern\":\"^line\",\"n\":5}");

      Assert.Contains("[showing 5 of 30 matching lines", r.Content);
   }

   [Fact]
   public void Grep_InvalidRegex_IsError()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), "x");

      var r = _Run(root, "{\"log\":1,\"mode\":\"grep\",\"pattern\":\"(\"}");

      Assert.True(r.IsError);
      Assert.Contains("invalid regex", r.Content);
   }

   [Fact]
   public void Step_LimitsWindow_ByNameOrNumber()
   {
      var root = _NewRoot();
      CommandLogStore.For(root).Add("build", new[]
      {
         new CommandLogStepInput("Setup", "s", "0", true, false, "setup out"),
         new CommandLogStepInput("Build", "b", "0", true, false, "build out"),
      }, failedStep: -1, totalSteps: 2);

      var byName = _Run(root, "{\"log\":1,\"step\":\"build\"}");
      var byNum  = _Run(root, "{\"log\":1,\"step\":\"1\"}");
      var bad    = _Run(root, "{\"log\":1,\"step\":\"Deploy\"}");

      Assert.Contains("4: build out", byName.Content);
      Assert.DoesNotContain("setup out", byName.Content);
      Assert.Contains("2: setup out", byNum.Content);
      Assert.True(bad.IsError);
   }

   [Fact]
   public void LongLines_AreCut()
   {
      var root = _NewRoot();
      _Add(CommandLogStore.For(root), new string('x', 2000));

      var r = _Run(root, "{\"log\":1}");

      Assert.Contains(" [...]", r.Content);
      Assert.DoesNotContain(new string('x', CommandLogTool.MAX_LINE_CHARS + 1), r.Content);
   }

   [Fact]
   public void Read_IsClampedToCharBudget()
   {
      var root = _NewRoot();
      var sb = new StringBuilder();
      for (int i = 0; i < 400; i++) sb.Append(new string('y', 400)).Append('\n');
      _Add(CommandLogStore.For(root), sb.ToString());

      var r = _Run(root, "{\"log\":1,\"n\":500}");

      Assert.True(r.Content.Length < CommandLogTool.MAX_CHARS + 1000);
      Assert.Contains("[showing lines", r.Content);
   }

   // -- helpers ----------------------------------------------------------------

   private static string _NewRoot() =>
      Path.Combine(Path.GetTempPath(), "slimcode-cmdlog-" + Guid.NewGuid().ToString("N"));

   private static CommandLog _Add(CommandLogStore store, string output) =>
      store.Add("build", new[] { new CommandLogStepInput("Build", "build.cmd", "0", true, false, output) },
                failedStep: -1, totalSteps: 1);

   private static string _Lines(int count)
   {
      var sb = new StringBuilder();
      for (int i = 1; i <= count; i++) sb.Append("line ").Append(i).Append('\n');
      return sb.ToString();
   }

   private static ToolResult _Run(string root, string json)
   {
      using var doc = JsonDocument.Parse(json);
      var ctx = new ToolContext(root, CancellationToken.None);
      return new CommandLogTool().ExecuteAsync(doc.RootElement.Clone(), ctx).GetAwaiter().GetResult();
   }
}
