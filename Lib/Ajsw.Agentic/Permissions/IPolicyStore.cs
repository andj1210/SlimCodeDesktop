// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

namespace Ajsw.Agentic.Permissions;

/// <summary>
/// One persistent layer of permission policy (global or per-project), as the
/// <see cref="PermissionGate"/> consults and updates it. The host owns where
/// and how it is stored.
/// </summary>
public interface IPolicyStore
{
   /// <summary>The live policy. Mutated in place by the gate before <see cref="Save"/>.</summary>
   PermissionPolicy Policy { get; }

   /// <summary>Persist <see cref="Policy"/>. Must not throw on I/O failure.</summary>
   void Save();
}
