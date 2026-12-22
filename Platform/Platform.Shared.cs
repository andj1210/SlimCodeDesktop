// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

namespace SlimCodeDesktop.Core;

// ---------------------------------------------------------------------------
// Contract for the per-OS Platform class
// ---------------------------------------------------------------------------
//
// Exactly one of Platform/Platform.Windows.cs and Platform/Platform.Linux.cs
// is compiled, selected by the $(TargetOS) property in the .csproj (defaults
// to the build host; override with `dotnet build -p:TargetOS=Linux`). Both
// declare `static class Platform` in this namespace, and both must provide
// every member listed below.
//
// Because only one file compiles, the compiler CANNOT tell you that the other
// one has drifted. Build the inactive side regularly -- it is a compile-only
// check and takes seconds:
//
//     dotnet build -p:TargetOS=Linux
//
// Required members:
//
// ShellDescription, WrapShell, ResolveProcess and RealPath are implemented
// once, with a runtime OS switch, in Ajsw.Agentic's PlatformPaths (the agent
// library needs them without this compile-time split); both Platform
// variants just delegate to it. ShellCommand lives there as well.
//
//   string ShellDescription
//       How the shell is invoked, phrased for a *model-facing* tool
//       description -- e.g. "cmd.exe /c" or "/bin/sh -c". This string ends up
//       in the tool definitions sent to the LLM, so it must name the syntax
//       the model is expected to write, not just an executable.
//
//   ShellCommand WrapShell(string command)
//       Wrap a user/model-authored command line so the OS shell runs it with
//       stderr folded into stdout. Callers redirect stdout only.
//
//   ShellCommand ResolveProcess(string command, IReadOnlyList<string> args)
//       Turn a bare program name plus argv into something the OS can actually
//       start, WITHOUT going through a shell: PATH lookup where the platform
//       doesn't do it for an argv launch, and any wrapping a non-image
//       launcher needs. Used for long-lived child processes (MCP stdio
//       servers) where WrapShell would be wrong -- a shell in between would
//       own the pipes and swallow the signal when the child dies.
//
//   bool TryPeekClipboardImage(out bool hasImage, out ulong token)
//       Answer "is there an image on the clipboard, and is it a different one
//       than last time?" WITHOUT reading the clipboard's contents. Returns
//       false when the OS offers no such cheap signal, in which case the two
//       out values are meaningless and the caller must fall back to Avalonia's
//       IClipboard (which costs a real read). `token` is an opaque identity:
//       compare it for equality, never order it.
//
//   bool PrefersReducedMotion()
//       True when the user asked the OS for fewer animations. Decorative
//       motion (Slimmy) then holds still. False where the OS offers no
//       cheap way to ask.
//
//   void SyncAppMenuEntry(bool enabled, Func<byte[]> iconPng)
//       Bring the OS application-menu entry in line with the "Add to
//       application menu" setting: create / refresh it when enabled, remove
//       the app's own one when not. `iconPng` is only called when needed.
//       No-op where the installer owns that entry (Windows).
//
//   string? RealPath(string existingPath)
//       The physical, fully resolved absolute path of an EXISTING file or
//       directory: every symlink / junction followed, short (8.3) names
//       expanded, in the same plain form Path.GetFullPath produces (no
//       \\?\ prefix). Null when the path cannot be opened or resolved --
//       e.g. a dangling link. The sandbox (ToolContext.Resolve) relies on
//       this to see where a path really lands.
//
//   bool InstallCustomTitleBar(Avalonia.Controls.Window window)
//       Extend the window's client area into the title bar and fix up
//       whatever native frame the OS still draws around it, so the app owns
//       the whole chrome (Avalonia draws caption buttons and title on top of
//       the app's theme-colored strip). Returns false, changing nothing, where
//       the OS / window manager's native decorations are kept. Call once,
//       right after construction.
//
// Deliberate namespace choice: these files live in Platform/ but declare
// namespace SlimCodeDesktop.Core. A `SlimCodeDesktop.Platform` namespace would
// make the unqualified name `Platform` ambiguous with its own namespace, and
// `using Avalonia;` already brings an `Avalonia.Platform` namespace into
// scope. If a future call site imports both and hits CS0104, alias it:
//
//     using Platform = SlimCodeDesktop.Core.Platform;
