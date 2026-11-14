// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using SlimCodeDesktop.Core;
using Xunit;

namespace SlimCodeDesktop.Tests;

public sealed class DesktopEntryTests : IDisposable
{
   private readonly string _dataHome =
      Path.Combine(Path.GetTempPath(), "slimcode-tests-" + Guid.NewGuid().ToString("N"));

   private static readonly byte[] s_icon = { 0x89, 0x50, 0x4E, 0x47 };

   public void Dispose()
   {
      try { Directory.Delete(_dataHome, true); } catch { }
   }

   [Fact]
   public void DataHome_PrefersAbsoluteXdgValue()
   {
      var xdg  = Path.Combine(Path.GetTempPath(), "xdg");
      var home = Path.GetTempPath();
      Assert.Equal(xdg, DesktopEntry.DataHome(xdg, home));
      Assert.Equal(Path.Combine(home, ".local", "share"), DesktopEntry.DataHome("relative/dir", home));
      Assert.Equal(Path.Combine(home, ".local", "share"), DesktopEntry.DataHome(null, home));
      Assert.Null(DesktopEntry.DataHome(null, null));
   }

   [Fact]
   public void BuildEntry_PlainPath_IsUnquoted()
   {
      var text = DesktopEntry.BuildEntry("/opt/slim/SlimCodeDesktop", "/icons/x.png");
      Assert.Contains("\nExec=/opt/slim/SlimCodeDesktop\n", text);
      Assert.Contains("\nTryExec=/opt/slim/SlimCodeDesktop\n", text);
      Assert.Contains("\nPath=/opt/slim\n", text);
      Assert.Contains("\nIcon=/icons/x.png\n", text);
      Assert.Contains("\nStartupWMClass=" + AppInfo.DesktopId + "\n", text);
      Assert.True(DesktopEntry.IsManaged(text));
   }

   [Fact]
   public void BuildEntry_QuotesAndEscapesExec()
   {
      // Space -> quoted; '$' escaped inside quotes; '%' doubled; the
      // backslash from quoting is doubled again by string escaping.
      var text = DesktopEntry.BuildEntry("/home/a b/$x%/SlimCodeDesktop", "/i.png");
      Assert.Contains("\nExec=\"/home/a b/\\\\$x%%/SlimCodeDesktop\"\n", text);
      Assert.Contains("\nTryExec=/home/a b/$x%/SlimCodeDesktop\n", text);
   }

   [Fact]
   public void Install_ThenRemove_LeavesNothing()
   {
      DesktopEntry.Install(_dataHome, "/opt/slim/SlimCodeDesktop", s_icon);
      Assert.True(File.Exists(DesktopEntry.EntryPath(_dataHome)));
      Assert.Equal(s_icon, File.ReadAllBytes(DesktopEntry.IconPath(_dataHome)));

      DesktopEntry.Remove(_dataHome);
      Assert.False(File.Exists(DesktopEntry.EntryPath(_dataHome)));
      Assert.False(File.Exists(DesktopEntry.IconPath(_dataHome)));
   }

   [Fact]
   public void Install_Unchanged_DoesNotRewrite()
   {
      DesktopEntry.Install(_dataHome, "/opt/slim/SlimCodeDesktop", s_icon);
      var entry = DesktopEntry.EntryPath(_dataHome);
      var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
      File.SetLastWriteTimeUtc(entry, stamp);

      DesktopEntry.Install(_dataHome, "/opt/slim/SlimCodeDesktop", s_icon);
      Assert.Equal(stamp, File.GetLastWriteTimeUtc(entry));

      DesktopEntry.Install(_dataHome, "/opt/moved/SlimCodeDesktop", s_icon);
      Assert.Contains("/opt/moved/", File.ReadAllText(entry));
   }

   [Fact]
   public void Remove_KeepsUserOwnedEntry()
   {
      var entry = DesktopEntry.EntryPath(_dataHome);
      Directory.CreateDirectory(Path.GetDirectoryName(entry)!);
      File.WriteAllText(entry, "[Desktop Entry]\nType=Application\nName=Mine\n");

      DesktopEntry.Remove(_dataHome);
      Assert.True(File.Exists(entry));
   }
}
