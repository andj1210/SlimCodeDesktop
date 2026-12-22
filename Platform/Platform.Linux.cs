// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Generic;
using Ajsw.Agentic.Tools.Platform;

namespace SlimCodeDesktop.Core;

/// <summary>
/// Linux implementation of the per-OS platform surface. Compiled when
/// <c>$(TargetOS) == Linux</c>. See Platform.Shared.cs for the contract
/// every OS variant must satisfy.
/// </summary>
public static class Platform
{
   /// <summary>Shell syntax the model is expected to write.</summary>
   public static string ShellDescription => PlatformPaths.ShellDescription;

   /// <summary>
   /// Native decorations: the window manager owns the frame, and drawn
   /// decorations on X11 also need app-side resize grips and shadow.
   /// </summary>
   public static bool InstallCustomTitleBar(Avalonia.Controls.Window window) => false;

   /// <summary>See <see cref="PlatformPaths.WrapShell"/>.</summary>
   public static ShellCommand WrapShell(string command) => PlatformPaths.WrapShell(command);

   /// <summary>See <see cref="PlatformPaths.ResolveProcess"/>.</summary>
   public static ShellCommand ResolveProcess(string command, IReadOnlyList<string> args) =>
      PlatformPaths.ResolveProcess(command, args);

   /// <summary>
   /// No cheap answer exists here, so this always declines and the caller
   /// falls back to asking Avalonia.
   ///
   /// X11 keeps the clipboard in the owning application: asking what is on it
   /// is a selection transfer, not a lookup, and there is no change signal
   /// without an XFIXES subscription on an X connection Avalonia does not
   /// expose. Wayland is stricter still -- a client only learns about the
   /// clipboard while it holds focus. The fallback lands close enough: the
   /// question is asked exactly when the window is activated, which is when
   /// Wayland would hand it over anyway.
   /// </summary>
   public static bool TryPeekClipboardImage(out bool hasImage, out ulong token)
   {
      hasImage = false;
      token    = 0;
      return false;
   }

   /// <summary>See <see cref="PlatformPaths.RealPath"/>.</summary>
   public static string? RealPath(string existingPath) => PlatformPaths.RealPath(existingPath);

   /// <summary>
   /// No portable signal: GNOME keeps it in gsettings, KDE in its own config,
   /// and neither is reachable without a D-Bus round trip. Animations stay
   /// on; the app setting is the off switch.
   /// </summary>
   public static bool PrefersReducedMotion() => false;

   /// <summary>
   /// Writes or removes the per-user launcher and icon (see
   /// <see cref="DesktopEntry"/>). The file I/O runs in the background and
   /// any failure is swallowed: a missing menu entry is not worth an error.
   ///
   /// Only the default profile acts, because the launcher starts that one
   /// (no --profile), and so two profiles never fight over one file. Debug
   /// builds stay out too, or every IDE run would repoint the menu entry at
   /// bin/Debug. A run through the `dotnet` host has no app binary to point
   /// at and is skipped as well.
   /// </summary>
   public static void SyncAppMenuEntry(bool enabled, System.Func<byte[]> iconPng)
   {
#if !DEBUG
      if (!AppPaths.IsDefaultProfile)
         return;

      var dataHome = DesktopEntry.DataHome(
         System.Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
         System.Environment.GetEnvironmentVariable("HOME"));
      if (dataHome == null)
         return;

      string? exePath = null;
      byte[]  icon    = System.Array.Empty<byte>();
      if (enabled)
      {
         exePath = System.Environment.ProcessPath;
         var appName = typeof(Platform).Assembly.GetName().Name;
         if (string.IsNullOrEmpty(exePath) || System.IO.Path.GetFileName(exePath) != appName)
            return;
         try { icon = iconPng(); } catch { return; }
      }

      System.Threading.Tasks.Task.Run(() =>
      {
         try
         {
            if (exePath != null)
               DesktopEntry.Install(dataHome, exePath, icon);
            else
               DesktopEntry.Remove(dataHome);
         }
         catch { }
      });
#endif
   }
}
