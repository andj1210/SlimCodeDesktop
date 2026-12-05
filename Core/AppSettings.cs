// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using SlimCodeDesktop.Agents.Settings;
using SlimCodeDesktop.Themes;

namespace SlimCodeDesktop.Core;

/// <summary>
/// Application-wide SlimCode preferences (i.e. settings that aren't tied to
/// any particular agent). Persisted to <c>slimcode_app.json</c> via
/// <see cref="AppSettingsStore"/>.
///
/// Add new knobs here as <c>[Setting]</c>-attributed properties; the config
/// UI picks them up automatically via reflection, no UI code changes needed.
///
/// Settings files written by older builds carry keys that no longer exist;
/// the deserializer ignores unknown properties, and the next save drops them.
/// </summary>
public sealed class AppSettings
{
   /// <summary>
   /// On by default: the indicator only appears when there is genuinely an
   /// image waiting, and ignoring it costs nothing. The switch exists for
   /// people who paste images constantly and want the button to stop
   /// appearing, and as the off ramp if some clipboard owner ever makes the
   /// probe misbehave.
   /// </summary>
   [Setting("Clipboard wizard",
      Help = "Offer a crop-and-attach button next to the prompt when you return "
           + "to SlimCode with an image on the clipboard.")]
   public bool ClipboardWizard { get; set; } = true;

   /// <summary>
   /// Lives here rather than in a shared store on purpose: this file is
   /// per-profile, so each profile carries its own accent and the default
   /// (Auto) already derives a distinct one from the profile name.
   /// </summary>
   [Setting("Accent color",
      Help = "Drives buttons, selected tabs and highlights. Auto derives a color from "
           + "the profile name, so a --profile session is recognizable at a glance. "
           + "Buttons and tabs re-color immediately; elements already drawn in the "
           + "chat keep the old color until restart.")]
   public AccentPreset Accent { get; set; } = AccentPreset.Auto;

   /// <summary>
   /// Off by default: MCP projects are a distinct project kind with their own
   /// setup, and most users never want one. The switch only controls whether
   /// new MCP projects can be created — projects that already exist keep
   /// working and stay editable after it is turned back off.
   /// </summary>
   [Setting("Enable MCP support (experimental)",
      Help = "Adds an 'Add MCP…' button to the project list. An MCP project gets "
           + "its tools from Model Context Protocol servers instead of the built-in "
           + "file / build / test tools. Existing MCP projects keep working when "
           + "this is off; only creating new ones is hidden.")]
   public bool EnableMcp { get; set; } = false;

   [Setting("Accent color override",
      Help = "Exact color as hex (e.g. #3DA8E5), overriding the preset above. "
           + "Leave empty to use the preset. Very dark or very light values are "
           + "nudged into a readable range; unparseable text is ignored.")]
   public string AccentColorHex { get; set; } = "";

   /// <summary>
   /// Raw semicolon-separated list; parsed by
   /// <see cref="SlimCodeDesktop.Agents.Native.Skills.SkillStore.ProjectSkillsDirs"/>.
   /// App-wide rather than per project so one convention covers every repo.
   /// </summary>
   [Setting("Project skill folders",
      Help = "Semicolon-separated folders, relative to the project root, that hold a "
           + "'skills' subfolder (e.g. .ai -> <project>\\.ai\\skills\\<name>\\SKILL.md). "
           + "On a name clash the earlier folder wins. The first folder is the one "
           + "'Create project skills folder' creates. Absolute paths are ignored.")]
   public string ProjectSkillFolders { get; set; } = ".ai";

   /// <summary>
   /// Off by default: it lets the model keep itself running past one context
   /// window without the user sending anything, which is the opposite of the
   /// harness's human-in-the-loop default. Gates the start_new_session and
   /// mark_long_horizon tools and the automatic continuation of a marked
   /// session; read when a session's tool set is built and again when one of
   /// the tools runs, so switching it off also stops a live session.
   /// </summary>
   [Setting("Allow long horizon",
      Help = "Model can start new sessions. When its context window runs low, the "
           + "model may hand the remaining work to a fresh session with a message it "
           + "writes on your behalf; the current session ends and stays resumable. A "
           + "session the model marked as long-horizon is also continued "
           + "automatically if it hits the context limit before handing over. "
           + "Applies to sessions started after the change.")]
   public bool AllowLongHorizon { get; set; } = false;

   /// <summary>
   /// Off by default: a cartoon in the header is not what everyone wants
   /// from a coding tool. Follows the OS "reduce motion" switch (Windows:
   /// "Animation effects") by freezing every pose on a single frame.
   /// </summary>
   [Setting("Show Slimmy",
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
   [Setting("Compact transcript",
      Help = "Folds the thinking between tool calls into the collapsed tool-call "
           + "group, so a run of think / call / think / call takes one line "
           + "instead of one per step. Thinking that leads to an answer stays "
           + "visible. Same switch as the 'compact' toggle in the session header.")]
   public bool CompactTranscript { get; set; } = false;

   /// <summary>
   /// On by default: without it the Linux tarball has no menu entry and the
   /// dock shows a generic icon. Off removes the launcher again (only one the
   /// app wrote itself). See <see cref="DesktopEntry"/>.
   /// </summary>
   [Setting("Add to application menu", OnlyOn = "linux",
      Help = "Keeps a SlimCode launcher with its icon in your application menu, "
           + "so it can be found and pinned to the dock, and points it at this "
           + "copy of SlimCode on each start. Only your own user account is "
           + "affected; no admin rights needed. Turning it off removes the entry. "
           + "Applies to the default profile only.")]
   public bool AddToAppMenu { get; set; } = true;
}
