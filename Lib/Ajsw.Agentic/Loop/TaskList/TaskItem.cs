// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

namespace Ajsw.Agentic.Loop.TaskList;

/// <summary>State of one <see cref="TaskItem"/> in the model's task list.</summary>
public enum TaskItemStatus
{
   Pending,
   InProgress,
   Completed,
   Cancelled,
}

/// <summary>One entry of the task list the model maintains via <see cref="SetTasksTool"/>.</summary>
public readonly record struct TaskItem(TaskItemStatus Status, string Text);
