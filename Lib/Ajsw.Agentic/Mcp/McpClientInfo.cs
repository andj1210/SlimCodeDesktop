// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

namespace Ajsw.Agentic.Mcp;

/// <summary>
/// The <c>clientInfo</c> an <see cref="McpClient"/> reports to the server at
/// initialize: the host application's name and version.
/// </summary>
public sealed record McpClientInfo(string Name, string Version);
