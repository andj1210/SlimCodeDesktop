// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Ajsw.Agentic.Loop;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SlimCodeDesktop.Agents.Native;
using SlimCodeDesktop.Themes;
using SlimCodeDesktop.Views.Native;

namespace SlimCodeDesktop.Views;

/// <summary>
/// Steering: messages the user sends while a turn is running.
///
/// Send during a run queues the composer's text and images instead of being
/// refused. The queue is shown above the composer, where each entry can still
/// be pulled back for editing or dropped. The loop takes the whole queue at
/// its next safe point — after a complete block of tool results, before the
/// next LLM request (see <see cref="AgentLoop.SteeringQueue"/>) — and the
/// messages turn into ordinary user bubbles at that position in the
/// transcript, persisted like any other user turn.
///
/// When the run ends without reaching another request (the model just
/// answered), whatever is still queued starts the next run. When it ends in
/// cancel or error, the queue goes back into the composer instead: the user
/// stopped the agent, so nothing should go out behind their back.
///
/// Queued messages never reach the permission gate. A pending prompt is
/// answered only by its overlay, and the loop cannot get to its injection
/// point while a tool call is still waiting for one.
/// </summary>
public partial class NativeAgentView
{
   /// <summary>Queue the composer's content behind the running turn.</summary>
   private void _QueueFromComposer()
   {
      var text   = TxtInput.Text ?? "";
      var images = Attachments.Snapshot();
      if (string.IsNullOrWhiteSpace(text) && images.Count == 0)
         return;

      _steeringQueue.Enqueue(new QueuedUserMessage(text, images));
      TxtInput.Text = "";
      Attachments.Clear();
      _scrollLatch.Arm();
   }

   /// <summary>
   /// Run-end bookkeeping for the queue, after <see cref="_RunTurn"/> has put
   /// the view back into its idle state. Either starts the next run from the
   /// queue or hands the queue back to the composer.
   /// </summary>
   private async Task _AfterRunQueue(bool stopped)
   {
      if (_steeringQueue.Count == 0 || _loop == null)
         return;

      if (stopped)
      {
         _RestoreQueueToComposer();
         return;
      }

      // Same preamble as a Send from the composer: a skill picked or a mode
      // flipped during the run applies to the turn the queue starts now.
      _scrollLatch.Arm();
      _DrainPendingSkills();
      _CommitPendingModeChange();
      await _RunTurn(ct => _loop!.RunQueuedAsync(ct));
   }

   /// <summary>
   /// Move every queued message back into the composer, oldest first and
   /// ahead of any draft typed since, separated by blank lines. Images are
   /// restaged with the composer's own.
   /// </summary>
   private void _RestoreQueueToComposer()
   {
      var queued = _steeringQueue.TakeAll();
      if (queued.Count == 0) return;

      var sb = new StringBuilder();
      foreach (var q in queued)
      {
         if (!string.IsNullOrWhiteSpace(q.Text))
            _AppendParagraph(sb, q.Text.Trim());
         if (q.Images != null)
            foreach (var img in q.Images) Attachments.Add(img);
      }
      _PrependToComposer(sb.ToString());
      AppendItem(new NoticeLine(queued.Count == 1
         ? "queued message returned to the prompt box"
         : queued.Count + " queued messages returned to the prompt box"));
   }

   private void _EditQueued(Guid id)
   {
      // Lost the race against the loop: the message is in history already
      // and its bubble is on its way. Nothing to edit any more.
      if (!_steeringQueue.TryRemove(id, out var q) || q == null)
         return;

      _PrependToComposer(q.Text.Trim());
      if (q.Images != null)
         foreach (var img in q.Images) Attachments.Add(img);
   }

   private void _RemoveQueued(Guid id) => _steeringQueue.TryRemove(id, out _);

   private void _PrependToComposer(string text)
   {
      if (string.IsNullOrEmpty(text)) return;
      var draft = TxtInput.Text ?? "";
      var sb = new StringBuilder(text);
      if (!string.IsNullOrWhiteSpace(draft))
         _AppendParagraph(sb, draft);
      TxtInput.Text = sb.ToString();
      TxtInput.CaretIndex = TxtInput.Text.Length;
      TxtInput.Focus();
   }

   private static void _AppendParagraph(StringBuilder sb, string text)
   {
      if (sb.Length > 0) sb.Append("\n\n");
      sb.Append(text);
   }

   /// <summary>Rebuild the pending strip above the composer (UI thread).</summary>
   private void _RefreshQueuedPanel()
   {
      var items = _steeringQueue.Snapshot();
      QueuedPanel.Children.Clear();
      QueuedPanel.IsVisible = items.Count > 0;
      foreach (var q in items)
         QueuedPanel.Children.Add(_BuildQueuedChip(q));
   }

   private Control _BuildQueuedChip(QueuedUserMessage q)
   {
      var label = new TextBlock
      {
         Text              = _ChipText(q),
         TextWrapping      = TextWrapping.Wrap,
         MaxLines          = 3,
         TextTrimming      = TextTrimming.CharacterEllipsis,
         Foreground        = ThemeBrushes.TextPrimary,
         FontSize          = 12,
         VerticalAlignment = VerticalAlignment.Center,
      };

      var badge = new TextBlock
      {
         Text              = "queued",
         FontSize          = 10,
         Foreground        = ThemeBrushes.TextMuted,
         VerticalAlignment = VerticalAlignment.Center,
         Margin            = new Thickness(0, 0, 8, 0),
      };
      ToolTip.SetTip(badge, "Sent to the agent after the current tool call(s) finish, " +
                            "or as the next turn if the agent stops first.");

      var btnEdit = _ChipButton("Edit", "Take this message back into the prompt box to change it");
      btnEdit.Click += (_, _) => _EditQueued(q.Id);
      var btnRemove = _ChipButton("✕", "Drop this queued message");
      btnRemove.Click += (_, _) => _RemoveQueued(q.Id);

      var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
      Grid.SetColumn(badge, 0);
      Grid.SetColumn(label, 1);
      Grid.SetColumn(btnEdit, 2);
      Grid.SetColumn(btnRemove, 3);
      grid.Children.Add(badge);
      grid.Children.Add(label);
      grid.Children.Add(btnEdit);
      grid.Children.Add(btnRemove);

      // Outlined rather than filled: it reads as a user bubble that has not
      // been delivered yet.
      return new Border
      {
         BorderBrush     = ThemeBrushes.AccentDark,
         BorderThickness = new Thickness(1),
         CornerRadius    = new CornerRadius(6),
         Background      = ThemeBrushes.PanelBackground,
         Padding         = new Thickness(8, 4),
         Opacity         = 0.85,
         Child           = grid,
      };
   }

   private static Button _ChipButton(string content, string tip)
   {
      var b = new Button
      {
         Content           = content,
         FontSize          = 11,
         Padding           = new Thickness(8, 1),
         Margin            = new Thickness(6, 0, 0, 0),
         VerticalAlignment = VerticalAlignment.Center,
      };
      ToolTip.SetTip(b, tip);
      return b;
   }

   private static string _ChipText(QueuedUserMessage q)
   {
      var text = q.Text.Trim();
      int n    = q.Images?.Count ?? 0;
      if (n == 0) return text;
      var att = n == 1 ? "[1 image]" : "[" + n + " images]";
      return text.Length > 0 ? text + "  " + att : att;
   }

   private readonly UserMessageQueue _steeringQueue = new();

   // Set from TurnCompleted on the loop thread, read after the run's task has
   // finished: tells a normal end (queue starts the next run) from a cancel
   // or error (queue returns to the composer).
   private volatile bool _lastRunFailed;
}
