## v0.0.10

### Highlights

- **Auto-detect context window** (per provider, llama.cpp & llama-swap): once per
  session, when the first reply starts streaming, SlimCode reads the context size
  the server runs with and sets the model's context window to it if it differs.
  A note in the chat shows the change. Switching the model checks again.

### Other changes
