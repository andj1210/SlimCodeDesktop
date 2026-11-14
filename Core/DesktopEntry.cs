// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using System.Text;

namespace SlimCodeDesktop.Core;

/// <summary>
/// Per-user launcher for freedesktop desktops (GNOME, KDE, Xfce, ...): a
/// <c>.desktop</c> file in <c>&lt;data home&gt;/applications</c> plus the app
/// icon in the hicolor theme. This is what makes the app show up in the menu
/// and gives its dock / top bar entry an icon -- the tarball ships neither,
/// so the app writes them itself, like Telegram or the JetBrains IDEs do.
///
/// Platform-neutral on purpose (plain file I/O, paths passed in) so the tests
/// can exercise it on Windows; only Platform.Linux.cs calls it for real.
///
/// The desktop id doubles as the X11 WM_CLASS (see Program.cs): GNOME pairs a
/// window with its launcher by that name, and Wayland compositors by the
/// file name, so the two must stay equal.
/// </summary>
public static class DesktopEntry
{
   /// <summary>Marks a launcher as written by the app, so only those get removed.</summary>
   public const string ManagedKey = "X-SlimCode-Managed";

   // Characters that force an Exec argument into double quotes (Desktop
   // Entry spec, "The Exec key").
   private const string ExecReserved = " \t\n\"'\\><~|&;$*?#()`";

   /// <summary>
   /// The XDG data home: <c>$XDG_DATA_HOME</c> when set to an absolute path,
   /// else <c>$HOME/.local/share</c>. Null without a usable home folder.
   /// </summary>
   public static string? DataHome(string? xdgDataHome, string? home)
   {
      if (!string.IsNullOrEmpty(xdgDataHome) && Path.IsPathRooted(xdgDataHome))
         return xdgDataHome;
      if (string.IsNullOrEmpty(home) || !Path.IsPathRooted(home))
         return null;
      return Path.Combine(home, ".local", "share");
   }

   /// <summary><c>&lt;data home&gt;/applications/&lt;id&gt;.desktop</c>.</summary>
   public static string EntryPath(string dataHome) =>
      Path.Combine(dataHome, "applications", AppInfo.DesktopId + ".desktop");

   /// <summary><c>&lt;data home&gt;/icons/hicolor/256x256/apps/&lt;id&gt;.png</c>.</summary>
   public static string IconPath(string dataHome) =>
      Path.Combine(dataHome, "icons", "hicolor", "256x256", "apps", AppInfo.DesktopId + ".png");

   /// <summary>
   /// The launcher's text. <c>Icon=</c> is an absolute path rather than a
   /// theme name: that needs no icon-cache refresh on any desktop.
   /// <c>TryExec=</c> makes desktops hide the entry once the install folder
   /// is deleted.
   /// </summary>
   public static string BuildEntry(string exePath, string iconPath)
   {
      var sb = new StringBuilder();
      sb.Append("[Desktop Entry]\n");
      sb.Append("Type=Application\n");
      sb.Append("Version=1.5\n");
      sb.Append("Name=" + _EscapeString(AppInfo.Name) + "\n");
      sb.Append("Comment=Coding agent desktop app\n");
      sb.Append("Exec=" + _EscapeString(_QuoteExecArg(exePath)) + "\n");
      sb.Append("TryExec=" + _EscapeString(exePath) + "\n");
      sb.Append("Path=" + _EscapeString(_ParentDir(exePath)) + "\n");
      sb.Append("Icon=" + _EscapeString(iconPath) + "\n");
      sb.Append("StartupWMClass=" + AppInfo.DesktopId + "\n");
      sb.Append("Terminal=false\n");
      sb.Append("Categories=Development;\n");
      sb.Append(ManagedKey + "=true\n");
      return sb.ToString();
   }

   /// <summary>
   /// Writes the launcher and icon, touching each file only when its content
   /// differs. An existing launcher of the same name is replaced, managed or
   /// not: that is the one the desktop pairs with this app's window.
   /// </summary>
   public static void Install(string dataHome, string exePath, byte[] iconPng)
   {
      var iconPath = IconPath(dataHome);
      _WriteIfChanged(iconPath, iconPng);
      _WriteIfChanged(EntryPath(dataHome), Encoding.UTF8.GetBytes(BuildEntry(exePath, iconPath)));
   }

   /// <summary>
   /// Removes a launcher this app wrote, and its icon. A launcher without
   /// <see cref="ManagedKey"/> is the user's own and stays, icon included.
   /// </summary>
   public static void Remove(string dataHome)
   {
      var entryPath = EntryPath(dataHome);
      if (File.Exists(entryPath))
      {
         if (!IsManaged(File.ReadAllText(entryPath)))
            return;
         File.Delete(entryPath);
      }
      var iconPath = IconPath(dataHome);
      if (File.Exists(iconPath))
         File.Delete(iconPath);
   }

   /// <summary>True when the launcher text carries <see cref="ManagedKey"/><c>=true</c>.</summary>
   public static bool IsManaged(string entryText)
   {
      foreach (var raw in entryText.Split('\n'))
      {
         var line = raw.Trim();
         if (line == ManagedKey + "=true")
            return true;
      }
      return false;
   }

   // -- private --------------------------------------------------------------

   // POSIX parent folder. Not Path.GetDirectoryName: on Windows (the tests)
   // that would rewrite the separators.
   private static string _ParentDir(string posixPath)
   {
      int slash = posixPath.LastIndexOf('/');
      return slash > 0 ? posixPath.Substring(0, slash) : "/";
   }

   // Desktop Entry "string" escaping, which every value goes through.
   private static string _EscapeString(string value)
   {
      var sb = new StringBuilder(value.Length);
      for (int i = 0; i < value.Length; i++)
      {
         char c = value[i];
         switch (c)
         {
            case '\\': sb.Append("\\\\"); break;
            case '\n': sb.Append("\\n");  break;
            case '\t': sb.Append("\\t");  break;
            case '\r': sb.Append("\\r");  break;
            case ' ' when i == 0: sb.Append("\\s"); break;
            default: sb.Append(c); break;
         }
      }
      return sb.ToString();
   }

   // One Exec argument: '%' doubled (field codes), quoted when it holds a
   // reserved character. String escaping is applied on top by the caller,
   // matching the spec's order (readers unescape the string first).
   private static string _QuoteExecArg(string arg)
   {
      arg = arg.Replace("%", "%%");
      if (arg.IndexOfAny(ExecReserved.ToCharArray()) < 0)
         return arg;

      var sb = new StringBuilder("\"");
      foreach (var c in arg)
      {
         if (c == '"' || c == '`' || c == '$' || c == '\\')
            sb.Append('\\');
         sb.Append(c);
      }
      sb.Append('"');
      return sb.ToString();
   }

   // Write-then-rename, so a desktop watching the folder never reads a half
   // written launcher; skipped entirely when the bytes already match.
   private static void _WriteIfChanged(string path, byte[] content)
   {
      if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
         return;

      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      var tmp = path + ".tmp";
      File.WriteAllBytes(tmp, content);
      File.Move(tmp, path, overwrite: true);
   }
}
