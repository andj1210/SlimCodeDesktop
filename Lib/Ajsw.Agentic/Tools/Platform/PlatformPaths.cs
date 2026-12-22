// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Ajsw.Agentic.Tools.Platform;

/// <summary>
/// The OS-specific bits the tools need: shell wrapping, process resolution
/// and real-path lookup. Selected at runtime (<see cref="OperatingSystem.IsWindows"/>),
/// so one library build serves every OS; everything that is not Windows takes
/// the POSIX branch.
/// </summary>
public static class PlatformPaths
{
   /// <summary>
   /// How the shell is invoked, phrased for a model-facing tool description:
   /// "cmd.exe /c" or "/bin/sh -c". Names the syntax the model is expected to write.
   /// </summary>
   public static string ShellDescription => OperatingSystem.IsWindows() ? "cmd.exe /c" : "/bin/sh -c";

   /// <summary>
   /// Wrap a user/model-authored command line so the OS shell runs it with
   /// stderr folded into stdout. Callers redirect stdout only.
   ///
   /// Windows: <c>cmd.exe /c &lt;command&gt; 2&gt;&amp;1</c>, raw-argument style
   /// (cmd.exe parses everything after /c itself, so the command must NOT be
   /// pre-tokenized; a duplicate 2&gt;&amp;1 is harmless). No profile / autorun.
   ///
   /// POSIX: <c>/bin/sh -c '&lt;command&gt; 2&gt;&amp;1'</c>, argv style: the
   /// command routinely contains quotes, and folding it into one command-line
   /// string would need escaping that .NET's Unix argument parser would undo
   /// incorrectly. /bin/sh rather than $SHELL: only POSIX sh is guaranteed,
   /// and -c is the one flag every shell agrees on. NON-login shell on
   /// purpose: a login shell would emit MOTD / profile chatter into the
   /// captured output; the inherited desktop environment usually has the
   /// right PATH anyway.
   /// </summary>
   public static ShellCommand WrapShell(string command)
   {
      if (OperatingSystem.IsWindows())
         return new ShellCommand("cmd.exe", "/c " + command + " 2>&1");
      return new ShellCommand("/bin/sh", null, new[] { "-c", command + " 2>&1" });
   }

   /// <summary>
   /// Turn a bare program name plus argv into something the OS can start,
   /// WITHOUT going through a shell. Used for long-lived child processes (MCP
   /// stdio servers), where a shell in between would own the pipes.
   ///
   /// POSIX: pass-through; execvp searches PATH and a shebang makes a script
   /// directly executable.
   ///
   /// Windows handles two problems:
   ///   - PATH lookup is not automatic for an argv-style launch, and the
   ///     interesting MCP launchers (npx, uvx, uv) live on PATH.
   ///   - npx and friends ship as <c>.cmd</c> shims, which are scripts, not
   ///     images. CreateProcess refuses them, so they are routed through cmd.exe
   ///     with <c>/s /c</c> and the whole command line in one pair of quotes
   ///     (the deterministic form: /s strips exactly the first and last quote).
   ///
   /// A command that resolves to nothing is returned unchanged so the caller
   /// surfaces the OS's own "not found" error rather than a synthetic one.
   /// </summary>
   public static ShellCommand ResolveProcess(string command, IReadOnlyList<string> args)
   {
      if (!OperatingSystem.IsWindows())
         return new ShellCommand(command, null, args);

      var resolved = _FindOnPath(command);
      if (resolved == null)
         return new ShellCommand(command, null, args);

      var ext = Path.GetExtension(resolved);
      bool isScript = ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                      ext.Equals(".bat", StringComparison.OrdinalIgnoreCase);
      if (!isScript)
         return new ShellCommand(resolved, null, args);

      var sb = new StringBuilder();
      sb.Append("/s /c \"").Append(_QuoteArg(resolved));
      foreach (var a in args)
         sb.Append(' ').Append(_QuoteArg(a));
      sb.Append('"');
      return new ShellCommand("cmd.exe", sb.ToString());
   }

   /// <summary>
   /// The physical, fully resolved absolute path of an EXISTING file or
   /// directory: every symlink / junction followed, short (8.3) names
   /// expanded, in the same plain form Path.GetFullPath produces (no
   /// <c>\\?\</c> prefix). Null when the path cannot be opened or resolved,
   /// e.g. a dangling link. The sandbox (ToolContext.Resolve) relies on this.
   /// </summary>
   public static string? RealPath(string existingPath)
   {
      return OperatingSystem.IsWindows() ? _RealPathWindows(existingPath) : _RealPathPosix(existingPath);
   }

   // -- windows --------------------------------------------------------------

   // Full path of `command` using PATH + PATHEXT, or null when nothing matches.
   // An already-rooted or extension-carrying name is only probed as given.
   private static string? _FindOnPath(string command)
   {
      if (string.IsNullOrWhiteSpace(command)) return null;

      var exts = new List<string> { "" };
      if (string.IsNullOrEmpty(Path.GetExtension(command)))
      {
         var pathext = Environment.GetEnvironmentVariable("PATHEXT")
                       ?? ".COM;.EXE;.BAT;.CMD";
         foreach (var e in pathext.Split(';'))
            if (!string.IsNullOrWhiteSpace(e)) exts.Add(e.Trim());
      }

      if (Path.IsPathRooted(command) || command.Contains('\\') || command.Contains('/'))
      {
         foreach (var e in exts)
         {
            var probe = command + e;
            if (File.Exists(probe)) return Path.GetFullPath(probe);
         }
         return null;
      }

      var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
      foreach (var dir in dirs)
      {
         if (string.IsNullOrWhiteSpace(dir)) continue;
         foreach (var e in exts)
         {
            string probe;
            try { probe = Path.Combine(dir.Trim(), command + e); }
            catch { continue; }
            if (File.Exists(probe)) return probe;
         }
      }
      return null;
   }

   // Quote one argument for the cmd.exe command line: wrap in quotes and
   // double any embedded quote. Backslashes need no treatment here because
   // the argument is consumed by cmd's parser, not by CommandLineToArgvW.
   private static string _QuoteArg(string arg) =>
      "\"" + (arg ?? "").Replace("\"", "\"\"") + "\"";

   /// <summary>
   /// Final on-disk path via <c>GetFinalPathNameByHandleW</c>: one call that
   /// resolves junctions, symlinks, 8.3 short names, subst drives and the
   /// real casing. Opening with zero access rights works even on files we
   /// may not read. The <c>\\?\</c> (<c>\\?\UNC\</c>) prefix is stripped so
   /// the result compares against <see cref="Path.GetFullPath(string)"/> output.
   /// </summary>
   private static string? _RealPathWindows(string existingPath)
   {
      var open = existingPath.Length >= 260 && !existingPath.StartsWith(@"\\", StringComparison.Ordinal)
                 ? @"\\?\" + existingPath
                 : existingPath;

      using var handle = CreateFileW(open, 0, FILE_SHARE_ALL, IntPtr.Zero,
                                     OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
      if (handle.IsInvalid)
         return null;

      var  buf = new char[512];
      uint len = GetFinalPathNameByHandleW(handle, buf, (uint)buf.Length, 0);
      if (len >= buf.Length)
      {
         // Too small: len is the required size including the terminator.
         buf = new char[len];
         len = GetFinalPathNameByHandleW(handle, buf, (uint)buf.Length, 0);
      }
      if (len == 0 || len >= buf.Length)
         return null;

      var path = new string(buf, 0, (int)len);
      if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
         return @"\\" + path.Substring(8);
      if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
         return path.Substring(4);
      return path;
   }

   private const uint FILE_SHARE_ALL             = 0x1 | 0x2 | 0x4;   // read | write | delete
   private const uint OPEN_EXISTING              = 3;
   private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;        // required to open directories

   [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
   private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
      string name, uint access, uint share, IntPtr security,
      uint disposition, uint flags, IntPtr template);

   [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
   private static extern uint GetFinalPathNameByHandleW(
      Microsoft.Win32.SafeHandles.SafeFileHandle handle, [Out] char[] buffer, uint length, uint flags);

   // -- posix ----------------------------------------------------------------

   /// <summary>
   /// libc <c>realpath(3)</c> with a NULL buffer: resolves every symlink in
   /// the path; the returned buffer is malloc'd and must be freed here.
   /// </summary>
   private static string? _RealPathPosix(string existingPath)
   {
      var p = realpath(existingPath, IntPtr.Zero);
      if (p == IntPtr.Zero)
         return null;
      try
      {
         return Marshal.PtrToStringUTF8(p);
      }
      finally
      {
         free(p);
      }
   }

   [DllImport("libc", SetLastError = true)]
   private static extern IntPtr realpath(
      [MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

   [DllImport("libc")]
   private static extern void free(IntPtr ptr);
}
