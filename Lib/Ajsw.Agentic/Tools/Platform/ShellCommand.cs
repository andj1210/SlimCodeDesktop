// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Generic;
using System.Diagnostics;

namespace Ajsw.Agentic.Tools.Platform;

/// <summary>
/// One shell invocation, resolved for the target OS. Produced by
/// <see cref="PlatformPaths.WrapShell"/>; apply it to a <see cref="ProcessStartInfo"/>
/// with <see cref="ApplyTo"/> rather than reading the fields directly, so
/// callers don't have to care which of the two argument styles is in play.
///
/// Two styles exist because the platforms disagree about quoting:
///   - <see cref="Arguments"/> (raw command line) is what <c>cmd.exe</c>
///     needs — it does its own idiosyncratic parsing of everything after
///     <c>/c</c>, and .NET must not pre-tokenize it.
///   - <see cref="ArgumentList"/> (pre-split argv) is what POSIX shells
///     need — the command being wrapped routinely contains quotes, and
///     round-tripping it through a single command-line string would require
///     escaping that .NET would then undo incorrectly.
/// </summary>
public readonly record struct ShellCommand(
   string Exe,
   string? Arguments = null,
   IReadOnlyList<string>? ArgumentList = null)
{
   /// <summary>Set FileName plus whichever argument style this command uses.</summary>
   public void ApplyTo(ProcessStartInfo psi)
   {
      psi.FileName = Exe;
      if (ArgumentList != null)
      {
         psi.ArgumentList.Clear();
         foreach (var a in ArgumentList)
            psi.ArgumentList.Add(a);
      }
      else
      {
         psi.Arguments = Arguments ?? "";
      }
   }
}
