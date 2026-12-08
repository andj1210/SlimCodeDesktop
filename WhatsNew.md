## v0.0.9

### Highlights
- **Steer a running agent:** you can now send a message while the agent is still working. It is queued above the prompt box, where you can still edit or drop it, and handed to the agent at its next opportunity (after the current tool calls finish) instead of waiting for the turn to end.
- **MCP projects get coding tools:** sessions in an MCP project now have the built-in file tools (read, write, images, PDFs, task list, skills) in addition to the tools of their MCP servers.
- **MCP:** Add support for receiving images through MCP tools (i.e. Blender etc.).
- **Several sessions of one project at once:** a project is no longer limited to one tab. While an agent is working you can open another session of the same project to read its history or to work in it. Clicking a session loads it into the project's idle tab, or into a new tab when every tab of the project is busy; "Open in new tab" in the session's right-click menu always opens a second one.
- **Agents keep working in the background:** closing the tab of a working agent with the "×" no longer stops it. The session leaves the tab strip and keeps running; a button in the tab bar ("N in background") and the session list bring it back. The Close button inside the session still ends it.
- **Context check:** the model has a new `context_usage` tool that tells it how much of its context window is used, so it can wrap up before it runs into the limit. Subagents have it too.
- **Long-horizon tasks (opt-in):** with "Allow long horizon" switched on in the agent settings, the model can end a session whose context is running low and continue in a new one (`start_new_session`), which starts with a handoff message the model wrote on your behalf. The new session takes over the tab; the previous one stays in the session list as its parent and can be revived by sending it a message. A session the model marked as long-horizon (`mark_long_horizon`) is continued automatically if it hits the context limit before handing over, briefed with its goal, last task list and the beginning and end of its log.
- **Activity indicators:** session rows, session cards, project rows and tabs show what a session is doing: ● agent working, ⚠ waiting for a permission prompt, ○ finished while you were looking elsewhere. In the sidebar the indicator sits in a fixed column at the left edge.
- **Compact transcript:** a new "compact" toggle in the session header folds the thinking between tool calls into the collapsed tool-call group, so a run of think / call / think / call takes one row instead of one per step. Thinking that leads to an answer stays visible. The switch applies to all sessions and is also available as "Compact transcript" in the application settings.

### Other changes
- New reasoning style for models: "Off, low, high, xhigh (Qwen 4 style)".
- The "×" on a tab is easier to hit: its click area now spans the full height of the tab and reaches its right edge.
- Build and test runs of one project are queued instead of running at the same time, so two sessions (or a session and its subagent) no longer build the same folder concurrently.
- A session that is open in a tab or working in the background can no longer be deleted; close it first.
- Settings are grouped under headings and reordered. "Allow long horizon" and "Project skill folders" moved from the application settings to the agent settings, and "Prompt Enter key" moved the other way; your existing values are carried over.
- Linux: SlimCode adds itself to your application menu with its icon, so it can be found and pinned to the dock, and the dock and top bar show the SlimCode icon. It only writes to your own user folder, with no admin rights needed. Turn it off with "Add to application menu" in the settings, which also removes the entry.
