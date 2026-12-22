// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using Ajsw.Agentic.Chat;

namespace Ajsw.Agentic.Loop;

/// <summary>
/// One message the user sent while a turn was running, waiting to be
/// injected at the loop's next safe point.
/// </summary>
public sealed class QueuedUserMessage
{
   public QueuedUserMessage(string text, IReadOnlyList<ImagePart>? images)
   {
      Text   = text ?? "";
      Images = images is { Count: > 0 } ? new List<ImagePart>(images) : null;
   }

   /// <summary>Identity for remove / edit; two queued messages may have equal text.</summary>
   public Guid Id { get; } = Guid.NewGuid();

   public string Text { get; }

   /// <summary>Images staged with the message; null when there were none.</summary>
   public IReadOnlyList<ImagePart>? Images { get; }
}

/// <summary>
/// Messages the user queued during a running turn ("steering"). The UI
/// enqueues and removes on its thread; the loop takes everything at once on
/// its own thread, at the point after a block of tool results and before the
/// next LLM request (see <see cref="AgentLoop.SteeringQueue"/>).
///
/// Take and remove are atomic against each other, so a message is either
/// still editable or already in history — never both.
/// </summary>
public sealed class UserMessageQueue
{
   /// <summary>
   /// Fires after any change, on the thread that made it (UI for enqueue /
   /// remove, the loop's for <see cref="TakeAll"/>). Subscribers marshal.
   /// </summary>
   public event Action? Changed;

   public int Count
   {
      get { lock (_lock) return _items.Count; }
   }

   public void Enqueue(QueuedUserMessage msg)
   {
      if (msg == null) throw new ArgumentNullException(nameof(msg));
      lock (_lock) _items.Add(msg);
      Changed?.Invoke();
   }

   /// <summary>
   /// Remove the message with <paramref name="id"/>. False when it is no
   /// longer queued — typically because the loop just injected it.
   /// </summary>
   public bool TryRemove(Guid id, out QueuedUserMessage? removed)
   {
      removed = null;
      lock (_lock)
      {
         int idx = _items.FindIndex(m => m.Id == id);
         if (idx < 0) return false;
         removed = _items[idx];
         _items.RemoveAt(idx);
      }
      Changed?.Invoke();
      return true;
   }

   /// <summary>Remove and return every queued message, oldest first. Empty when none.</summary>
   public IReadOnlyList<QueuedUserMessage> TakeAll()
   {
      List<QueuedUserMessage> taken;
      lock (_lock)
      {
         if (_items.Count == 0) return Array.Empty<QueuedUserMessage>();
         taken = new List<QueuedUserMessage>(_items);
         _items.Clear();
      }
      Changed?.Invoke();
      return taken;
   }

   /// <summary>Copy of the queue for display, oldest first.</summary>
   public IReadOnlyList<QueuedUserMessage> Snapshot()
   {
      lock (_lock) return _items.ToArray();
   }

   private readonly object _lock = new();
   private readonly List<QueuedUserMessage> _items = new();
}
