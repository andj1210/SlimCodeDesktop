## v0.0.10

### Highlights

- **Auto-detect context window** (per provider, llama.cpp & llama-swap): once per
  session, when the first reply starts streaming, SlimCode reads the context size
  the server runs with and sets the model's context window to it if it differs.
  A note in the chat shows the change. Switching the model checks again.

### Other changes

- **Agent core is now a library** (`Ajsw.Agentic`): the agent loop, tools, MCP
  client, permissions, subagents and skills moved into a UI-free class library,
  with SlimCode Desktop as its first host. It is GPL-3.0-only like the app;
  relaxing the library's license is being considered for later.
