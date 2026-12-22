// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Ajsw.Agentic.Chat;
using Ajsw.Agentic.Tools;
using Ajsw.Agentic.Tools.Context;
using Ajsw.Agentic.Tools.Documents;

namespace Ajsw.Agentic.Mcp;

/// <summary>
/// Adapts one MCP-advertised tool to <see cref="ITool"/>, so an MCP project's
/// session uses the same agent loop, permission gate, tool cards and audit log
/// as a coding session — only the registry behind them differs.
///
/// The schema travels verbatim: it is already JSON Schema, and rewriting it
/// could only introduce a mismatch between what the model is told and what the
/// server validates.
/// </summary>
public sealed class McpTool : ITool
{
   public McpTool(McpServerHandle handle, McpToolInfo info)
   {
      _handle = handle;
      _info   = info;
      Name    = handle.QualifiedName(info.Name);
   }

   /// <summary>The server-side name, without the server prefix.</summary>
   public string RemoteName => _info.Name;

   /// <summary>The server this tool belongs to.</summary>
   public McpServerHandle Handle => _handle;

   public string Name { get; }

   public string Description
   {
      get
      {
         // Name the server in the description: two servers can offer tools
         // that differ only in which system they act on, and the prefix alone
         // doesn't say what "files" or "prod" mean.
         var body = string.IsNullOrWhiteSpace(_info.Description)
                    ? "(the server supplied no description)"
                    : _info.Description;
         return "[" + _handle.Name + "] " + body;
      }
   }

   /// <summary>
   /// Read only when the server says so. An absent <c>readOnlyHint</c> is
   /// treated as Execute rather than Read: this decides whether the gate
   /// auto-allows the call, and a server that declined to annotate has not
   /// earned that.
   /// </summary>
   public ToolCategory Category =>
      _info.ReadOnlyHint == true ? ToolCategory.Read : ToolCategory.Execute;

   public string ParametersJsonSchema => _info.InputSchemaJson;

   public string ArgsPreview(JsonElement args) => ToolPreview.DefaultPreview(args);

   public async Task<ToolResult> ExecuteAsync(JsonElement args, ToolContext ctx)
   {
      // Raw text, not a re-serialization: the model's arguments already
      // satisfy (or fail) the server's schema, and normalizing them here
      // would hide which of the two disagreed.
      var argsJson = args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText();

      var result = await _handle.CallAsync(RemoteName, argsJson, ctx.Cancel).ConfigureAwait(false);

      var text   = result.Text;
      var images = _IngestImages(result.Images, ref text);

      return new ToolResult { IsError = result.IsError, Content = text, Images = images };
   }

   // -- images ---------------------------------------------------------------

   /// <summary>
   /// Decode the server's image parts through the same pipeline as a dropped
   /// image or read_image (<see cref="ImageIngest"/>): downscaled to the pixel
   /// cap and re-encoded, so a server can't push a 50-megapixel frame into
   /// every later request. The bytes are third-party input; anything that
   /// fails to decode becomes a note in the text instead of an error, so the
   /// textual part of the result still reaches the model.
   /// </summary>
   private List<ImagePart>? _IngestImages(List<McpImage>? source, ref string text)
   {
      if (source == null || source.Count == 0) return null;

      var images = new List<ImagePart>();
      var notes  = new StringBuilder();

      for (int i = 0; i < source.Count; i++)
      {
         var src   = source[i];
         var label = "image " + (i + 1);

         if (images.Count >= MAX_IMAGES_PER_CALL)
         {
            notes.Append('\n').Append(label).Append(" dropped: at most ")
                 .Append(MAX_IMAGES_PER_CALL).Append(" images are accepted per call.");
            continue;
         }
         if (src.Base64.Length / 4L * 3 > ImageIngest.MAX_SOURCE_BYTES)
         {
            notes.Append('\n').Append(label).Append(" dropped: larger than ")
                 .Append(ImageIngest.MAX_SOURCE_BYTES / (1024 * 1024)).Append(" MB.");
            continue;
         }

         byte[] bytes;
         try { bytes = Convert.FromBase64String(src.Base64); }
         catch (FormatException)
         {
            notes.Append('\n').Append(label).Append(" dropped: the data is not valid base64.");
            continue;
         }

         bool jpeg = string.Equals(src.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(src.MimeType, "image/jpg",  StringComparison.OrdinalIgnoreCase);
         var name  = _handle.Name + "__" + RemoteName + " #" + (i + 1);

         if (!ImageIngest.TryLoadBytes(bytes, name, jpeg, out var image, out var error) || image == null)
         {
            notes.Append('\n').Append(label).Append(" dropped: ").Append(error ?? "not a readable image").Append('.');
            continue;
         }
         images.Add(image);
      }

      if (images.Count > 0)
      {
         notes.Append('\n').Append(images.Count == 1
            ? "The image follows in the next message."
            : "The " + images.Count + " images follow in the next message, in this order.");
      }
      text += notes.ToString();

      return images.Count > 0 ? images : null;
   }

   // -- constants ------------------------------------------------------------

   /// <summary>
   /// Every delivered image stays in the conversation (and every later
   /// request) for the rest of the session; a server returning a whole
   /// gallery per call would eat the context window in a few turns.
   /// </summary>
   private const int MAX_IMAGES_PER_CALL = 8;

   // -- fields ---------------------------------------------------------------

   private readonly McpServerHandle _handle;
   private readonly McpToolInfo     _info;
}
