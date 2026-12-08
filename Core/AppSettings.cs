// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using SlimCodeDesktop.Agents.Settings;
using SlimCodeDesktop.Themes;

namespace SlimCodeDesktop.Core;

/// <summary>
/// What a plain Enter does in the prompt box. Nothing else about the input
/// changes: the other combination always does the opposite.
/// </summary>
public enum PromptSubmitMode
{
   /// <summary>Enter = new line, Shift+Enter = send. Matches the CLI agents.</summary>
   [SettingChoice("Structured text (Enter = new line, Shift+Enter = send)")]
   StructuredText = 0,

   /// <summary>Enter = send, Shift+Enter = new line. Matches chat apps.</summary>
   [SettingChoice("Vibe coder (Enter = send, Shift+Enter = new line)")]
   VibeCoder = 1,
}

/// <summary>
/// Application-wide SlimCode preferences: how the window looks and behaves,
/// as opposed to what the agent does (that lives in the agent's own settings,
/// e.g. <c>NativeAgentSettings</c>). Persisted to <c>slimcode_app.json</c> via
/// <see cref="AppSettingsStore"/>.
///
/// Add new knobs here as <c>[Setting]</c>-attributed properties; the config
/// UI picks them up automatically via reflection, no UI code changes needed.
/// <c>Order</c> fixes the position on the page and <c>Group</c> the heading
/// above it; declarations below follow the same order.
///
/// Settings files written by older builds carry keys that no longer exist;
/// the deserializer ignores unknown properties, and the next save drops them.
/// Keys that moved to the agent settings are carried over once by
/// <see cref="SettingsRelocation"/>.
/// </summary>
public sealed class AppSettings
{
   public const string GROUP_APPEARANCE = "Appearance";
   public const string GROUP_INPUT      = "Input";
   public const string GROUP_FEATURES   = "Features";
   public const string GROUP_DESKTOP    = "Desktop integration";

   // -- Appearance ---------------------------------------------------------------

   /// <summary>
   /// Lives here rather than in a shared store on purpose: this file is
   /// per-profile, so each profile carries its own accent and the default
   /// (Auto) already derives a distinct one from the profile name.
   /// </summary>
   [Setting("Accent color", Group = GROUP_APPEARANCE, Order = 10,
      Help = "Drives buttons, selected tabs and highlights. Auto derives a color from "
           + "the profile name, so a --profile session is recognizable at a glance. "
           + "Buttons and tabs re-color immediately; elements already drawn in the "
           + "chat keep the old color until restart.")]
   public AccentPreset Accent { get; set; } = AccentPreset.Auto;

   [Setting("Accent color override", Group = GROUP_APPEARANCE, Order = 20,
      Help = "Exact color as hex (e.g. #3DA8E5), overriding the preset above. "
           + "Leave empty to use the preset. Very dark or very light values are "
           + "nudged into a readable range; unparseable text is ignored.")]
   public string AccentColorHex { get; set; } = "";

   /// <summary>
   /// Off by default: a cartoon in the header is not what everyone wants
   /// from a coding tool. Follows the OS "reduce motion" switch (Windows:
   /// "Animation effects") by freezing every pose on a single frame.
   /// </summary>
   [Setting("Show Slimmy", Group = GROUP_APPEARANCE, Order = 30,
      Help = "Shows the SlimCode agent as a small animated figure in the session "
           + "header, acting out what the model is doing (reading the prompt, "
           + "thinking, writing a tool call, waiting on a subagent). Holds still "
           + "when the OS asks for reduced motion.")]
   public bool ShowSlimmy { get; set; } = false;

   /// <summary>
   /// Off by default: folding the reasoning away changes what a transcript
   /// looks like, which should be a choice. Also flipped by the "compact"
   /// toggle in every session header; open sessions regroup immediately.
   /// </summary>
   [Setting("Compact transcript", Group = GROUP_APPEARANCE, Order = 40,
      Help = "Folds the thinking between tool calls into the collapsed tool-call "
           + "group, so a run of think / call / think / call takes one line "
           + "instead of one per step. Thinking that leads to an answer stays "
           + "visible. Same switch as the 'compact' toggle in the session header.")]
   public bool CompactTranscript { get; set; } = false;

   // -- Input --------------------------------------------------------------------

   /// <summary>
   /// Read on every key press in the prompt box, so a change reaches open
   /// sessions at once. Was an agent setting in earlier builds.
   /// </summary>
   [Setting("Prompt Enter key", Group = GROUP_INPUT, Order = 50,
      Help = "How the prompt box treats Enter. 'Structured text' keeps Enter for new "
           + "lines and sends with Shift+Enter — safer for multi-line prompts. 'Vibe "
           + "coder' sends on Enter and inserts a new line with Shift+Enter, like most "
           + "chat apps. Takes effect immediately, including in open sessions.")]
   public PromptSubmitMode PromptSubmit { get; set; } = PromptSubmitMode.StructuredText;

   /// <summary>
   /// On by default: the indicator only appears when there is genuinely an
   /// image waiting, and ignoring it costs nothing. The switch exists for
   /// people who paste images constantly and want the button to stop
   /// appearing, and as the off ramp if some clipboard owner ever makes the
   /// probe misbehave.
   /// </summary>
   [Setting("Clipboard wizard", Group = GROUP_INPUT, Order = 60,
      Help = "Offer a crop-and-attach button next to the prompt when you return "
           + "to SlimCode with an image on the clipboard.")]
   public bool ClipboardWizard { get; set; } = true;

   // -- Features -----------------------------------------------------------------

   /// <summary>
   /// Off by default: MCP projects are a distinct project kind with their own
   /// setup, and most users never want one. The switch only controls whether
   /// new MCP projects can be created — projects that already exist keep
   /// working and stay editable after it is turned back off.
   /// </summary>
   [Setting("Enable MCP support (experimental)", Group = GROUP_FEATURES, Order = 70,
      Help = "Adds an 'Add MCP…' button to the project list. An MCP project gets "
           + "its tools from Model Context Protocol servers instead of the built-in "
           + "file / build / test tools. Existing MCP projects keep working when "
           + "this is off; only creating new ones is hidden.")]
   public bool EnableMcp { get; set; } = false;

   // -- Desktop integration ------------------------------------------------------

   /// <summary>
   /// On by default: without it the Linux tarball has no menu entry and the
   /// dock shows a generic icon. Off removes the launcher again (only one the
   /// app wrote itself). See <see cref="DesktopEntry"/>.
   /// </summary>
   [Setting("Add to application menu", OnlyOn = "linux", Group = GROUP_DESKTOP, Order = 80,
      Help = "Keeps a SlimCode launcher with its icon in your application menu, "
           + "so it can be found and pinned to the dock, and points it at this "
           + "copy of SlimCode on each start. Only your own user account is "
           + "affected; no admin rights needed. Turning it off removes the entry. "
           + "Applies to the default profile only.")]
   public bool AddToAppMenu { get; set; } = true;
}
