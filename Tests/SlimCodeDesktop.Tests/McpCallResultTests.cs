// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using SlimCodeDesktop.Agents.Native.Mcp;
using SlimCodeDesktop.Agents.Native.Tools;
using Xunit;

namespace SlimCodeDesktop.Tests;

public sealed class McpCallResultTests
{
   [Fact]
   public void FromResult_KeepsImagePartsAndMarksThemInText()
   {
      using var doc = JsonDocument.Parse(
         "{\"content\":[" +
         "{\"type\":\"text\",\"text\":\"viewport\"}," +
         "{\"type\":\"image\",\"mimeType\":\"image/png\",\"data\":\"AAAA\"}," +
         "{\"type\":\"audio\",\"mimeType\":\"audio/wav\",\"data\":\"AAAA\"}]}");

      var r = McpCallResult.FromResult(doc.RootElement);

      Assert.False(r.IsError);
      Assert.NotNull(r.Images);
      Assert.Single(r.Images!);
      Assert.Equal("image/png", r.Images![0].MimeType);
      Assert.Equal("AAAA", r.Images[0].Base64);
      Assert.Contains("viewport", r.Text);
      Assert.Contains("[image 1: image/png]", r.Text);
      Assert.Contains("[audio omitted", r.Text);
   }

   [Fact]
   public void FromResult_ImageWithoutData_IsAnnouncedNotKept()
   {
      using var doc = JsonDocument.Parse("{\"content\":[{\"type\":\"image\",\"mimeType\":\"image/png\"}]}");

      var r = McpCallResult.FromResult(doc.RootElement);

      Assert.Null(r.Images);
      Assert.Contains("image omitted", r.Text);
   }

   [Fact]
   public void CreateMcp_IncludesBuiltInFileTools()
   {
      var r = ToolRegistry.CreateMcp(System.Array.Empty<McpServerHandle>());

      Assert.True(r.TryGet("read_file",  out _));
      Assert.True(r.TryGet("read_image", out _));
      Assert.True(r.TryGet("edit_file",  out _));
   }
}
