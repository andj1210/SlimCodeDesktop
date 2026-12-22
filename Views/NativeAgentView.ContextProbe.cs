// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System.Threading;
using System.Threading.Tasks;
using Ajsw.Agentic.Llm;
using Ajsw.Agentic.Llm.Discovery;
using Ajsw.Agentic.Llm.OpenAi;
using Ajsw.Agentic.Loop;
using SlimCodeDesktop.Agents.Native;
using SlimCodeDesktop.Views.Native;

namespace SlimCodeDesktop.Views;

/// <summary>
/// Context-window auto-detection (<see cref="ProviderInfo.AutoDetectContext"/>).
///
/// One lookup per session: armed when the session's loop is built, and again
/// after a model switch, since that is a different catalog entry. It fires at
/// the first streamed token of a run, not on send: on llama-swap a cold model
/// load happens inside the Prefill phase, and the model only reports its
/// context once it is loaded. A run that fails before its first token leaves
/// the lookup armed for the next one; a lookup that finds nothing is not
/// retried.
///
/// The catalog value only feeds the gauge, context_usage and the long-horizon
/// overflow check, all of which read it when they need it, so a value that
/// lands mid-run is harmless.
/// </summary>
public partial class NativeAgentView
{
   /// <summary>Allow one context lookup on the current loop.</summary>
   private void _ArmContextProbe() => Interlocked.Exchange(ref _ctxProbeArmed, 1);

   /// <summary>
   /// Loop thread, on every phase change. The first change to a streaming
   /// phase claims the armed lookup; everything else is left to the UI thread.
   /// </summary>
   private void _OnPhaseForContextProbe(AgentLoop loop, TurnPhase phase)
   {
      if (phase != TurnPhase.Thinking && phase != TurnPhase.Output && phase != TurnPhase.ToolArgs)
         return;
      if (Interlocked.Exchange(ref _ctxProbeArmed, 0) == 0)
         return;
      UiPost(() => _StartContextProbe(loop));
   }

   private void _StartContextProbe(AgentLoop loop)
   {
      if (_agent == null || !ReferenceEquals(_loop, loop)) return;
      var provName = _loopProvider;
      var modelId  = _loopModelId;
      var prov     = _agent.Settings.ResolveProvider(provName);
      if (prov == null || !prov.AutoDetectContext || string.IsNullOrWhiteSpace(modelId)) return;
      if (string.IsNullOrWhiteSpace(prov.BaseUrl)) return;

      var baseUrl = prov.BaseUrl;
      var apiKey  = NullIfBlank(prov.ApiKey);
      _ = Task.Run(async () =>
      {
         var detected = await ContextWindowProbe
            .TryGetContextWindowAsync(baseUrl, apiKey, modelId!, CancellationToken.None)
            .ConfigureAwait(false);
         if (detected is int window)
            UiPost(() => _ApplyDetectedContext(loop, provName, modelId!, window));
      });
   }

   /// <summary>
   /// Write the detected size into the catalog. Resolved again by name: the
   /// catalog dialog replaces the provider objects when it saves, so the ones
   /// seen at lookup time may be orphans by now.
   /// </summary>
   private void _ApplyDetectedContext(AgentLoop loop, string? provName, string modelId, int window)
   {
      if (_agent == null) return;
      var prov  = _agent.Settings.ResolveProvider(provName);
      var model = prov?.FindModel(modelId);
      if (prov == null || model == null || !prov.AutoDetectContext) return;
      if (model.ContextWindow == window) return;

      var previous = model.ContextWindow;
      model.ContextWindow = window;
      _store?.SaveAgent(_agent);
      UpdateGaugeWindow();

      // The catalog is updated either way; the note only belongs to the
      // session the lookup was made for.
      if (ReferenceEquals(_loop, loop))
         AppendItem(new NoticeLine("context window detected: " + previous + " → " + window
                                   + " tokens (" + modelId + ")"));
   }

   // -- fields ---------------------------------------------------------------

   // 1 while the current loop may still make its one context lookup. Set on
   // the UI thread, claimed on the loop thread, hence Interlocked.
   private int _ctxProbeArmed;
}
