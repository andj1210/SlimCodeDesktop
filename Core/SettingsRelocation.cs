// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Linq;
using System.Text.Json;
using SlimCodeDesktop.Agents;
using SlimCodeDesktop.Agents.Native;

namespace SlimCodeDesktop.Core;

/// <summary>
/// Carries settings that moved between the application and the agent
/// settings file over to their new home, so an upgrade keeps the user's
/// values instead of falling back to the defaults:
///
///   app → agent: allowLongHorizon, projectSkillFolders
///   agent → app: promptSubmit
///
/// A value is copied only when the old file has the key and the new one does
/// not. Both files are saved right after startup, which adds the key to the
/// new file and drops it from the old one, so this is a no-op from then on.
/// Run after <see cref="AgentSettingsStore.Apply"/> and before those saves.
/// </summary>
public static class SettingsRelocation
{
   public static void Run(AppSettingsStore app, AgentSettingsStore agents)
   {
      var na = AgentRegistry.All.OfType<NativeAgent>().FirstOrDefault();
      if (na == null) return;

      var appRaw   = app.LoadedRaw;
      var agentRaw = agents.LoadedSection(na.Id);
      bool agentChanged = false;

      if (!_Has(agentRaw, "allowLongHorizon")
          && _TryGet(appRaw, "allowLongHorizon", out var lh)
          && lh.ValueKind is JsonValueKind.True or JsonValueKind.False)
      {
         na.Settings.AllowLongHorizon = lh.GetBoolean();
         agentChanged = true;
      }

      if (!_Has(agentRaw, "projectSkillFolders")
          && _TryGet(appRaw, "projectSkillFolders", out var sf)
          && sf.ValueKind == JsonValueKind.String)
      {
         na.Settings.ProjectSkillFolders = sf.GetString() ?? "";
         agentChanged = true;
      }

      if (agentChanged)
         agents.SaveAgent(na);

      if (!_Has(appRaw, "promptSubmit")
          && _TryGet(agentRaw, "promptSubmit", out var ps)
          && ps.ValueKind == JsonValueKind.String
          && Enum.TryParse<PromptSubmitMode>(ps.GetString(), true, out var mode))
      {
         app.Values.PromptSubmit = mode;
         app.Save();
      }
   }

   private static bool _Has(JsonElement obj, string key) => _TryGet(obj, key, out _);

   // Case-insensitive, like the stores' deserializer.
   private static bool _TryGet(JsonElement obj, string key, out JsonElement value)
   {
      value = default;
      if (obj.ValueKind != JsonValueKind.Object) return false;
      foreach (var p in obj.EnumerateObject())
      {
         if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
         {
            value = p.Value;
            return true;
         }
      }
      return false;
   }
}
