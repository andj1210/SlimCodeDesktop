// Copyright 2026 Andreas Jung
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SlimCodeDesktop.Agents.Native.Sessions;
using SlimCodeDesktop.Themes;
using SlimCodeDesktop.Views;
using SlimCodeDesktop.Views.Native;

namespace SlimCodeDesktop;

/// <summary>
/// Native session tab management: one <see cref="NativeAgentView"/> per open
/// SlimCode Agent session, hosted in <c>NativeHost</c>, with a strip of tab
/// headers above the content area.
///
/// A project can have several session tabs, each bound to a different stored
/// session; a session is never open twice (two views appending to one
/// transcript file would corrupt it), so every open goes through
/// <see cref="_FindTabForSession"/> first.
///
/// A session whose agent is working survives its tab being closed: the tab
/// leaves the strip but its view stays alive ("detached", see
/// <see cref="_DetachTab"/>) and is brought back from the session pickers or
/// the tab bar's background button.
/// </summary>
public partial class MainWindow
{
   // -- tab model --------------------------------------------------------------

   /// <summary>
   /// One strip tab: either a native session (Session non-null) or a
   /// subagent viewer grouped under its parent session tab (Viewer + Run +
   /// Parent non-null). Content is whichever control fills the host.
   /// </summary>
   private sealed class NativeTab
   {
      public string           ProjectPath = "";
      public Control          Content     = null!;
      public NativeAgentView? Session;
      public SubagentViewer?  Viewer;
      public Agents.Native.SubagentRun? Run;
      public NativeTab?       Parent;

      /// <summary>
      /// True for any tab grouped under a session (currently: a subagent
      /// viewer) rather than being one. Child tabs have no
      /// <see cref="Session"/>, so every path that reaches for it must check
      /// this first — spelling the test out per-call is what put a null deref
      /// in both the badge and the close handler.
      /// </summary>
      public bool IsChild => Viewer != null;

      /// <summary>Viewer tabs: the task text (live tabs read Run.TaskText;
      /// replay tabs have no run) and, for replay tabs, the transcript file
      /// they render — the dedup key when "view" is clicked again.</summary>
      public string?          ViewerTask;
      public string?          ViewerSource;

      public Border           Header      = null!;
      public TextBlock        Label       = null!;
      public TextBlock        Badge       = null!;

      /// <summary>Session tabs: viewer tabs the user closed. They stay alive
      /// (subscribed, transcript intact) and can be reopened from the session
      /// tab's context menu; destroyed only when the session closes.</summary>
      public List<NativeTab>  HiddenViewers = new();

      /// <summary>Session tabs: a run ended while the user was looking at
      /// something else. Cleared when the tab is next shown.</summary>
      public bool             Unseen;

      /// <summary>Stamp of the last activation; the highest one among a
      /// project's tabs is the tab the user last worked in.</summary>
      public int              ActivatedSeq;
   }

   /// <summary>
   /// What a session is doing, for the status glyphs. Ordered by urgency: the
   /// roll-up over several sessions is simply the highest value.
   /// </summary>
   private enum SessionActivity { None, Unseen, Working, Prompt }

   // Tabs in the strip, in strip order (session tabs and their viewers).
   private readonly List<NativeTab> _nativeTabs = new();
   // Session tabs closed while busy: out of the strip, view still alive.
   private readonly List<NativeTab> _detachedTabs = new();
   private NativeTab?               _activeTab;
   private int                      _activationSeq;

   // -- lookup ------------------------------------------------------------------

   /// <summary>Every live session tab: the ones in the strip, then the detached ones.</summary>
   private IEnumerable<NativeTab> _SessionTabs()
   {
      foreach (var t in _nativeTabs)
         if (t.Session != null) yield return t;
      foreach (var t in _detachedTabs)
         yield return t;
   }

   private static bool _SamePath(string a, string b) =>
      string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

   /// <summary>The live tab (strip or detached) holding a stored session, or null.</summary>
   private NativeTab? _FindTabForSession(string projectPath, string sessionId)
   {
      foreach (var t in _SessionTabs())
         if (_SamePath(t.ProjectPath, projectPath) &&
             string.Equals(t.Session!.CurrentSessionId, sessionId, StringComparison.Ordinal))
            return t;
      return null;
   }

   /// <summary>The project's strip tab the user last worked in, or null.</summary>
   private NativeTab? _FindStripTab(string projectPath)
   {
      NativeTab? best = null;
      foreach (var t in _nativeTabs)
         if (t.Session != null && _SamePath(t.ProjectPath, projectPath) &&
             (best == null || t.ActivatedSeq > best.ActivatedSeq))
            best = t;
      return best;
   }

   /// <summary>
   /// A strip tab of the project that a click in the session list may take
   /// over. Never one with a turn in flight or a prompt waiting; a
   /// half-written message only protects a *live* session - an empty tab
   /// loses nothing by being bound, and the draft text survives it.
   /// With <paramref name="blankOnly"/>, only a tab holding no session at all.
   /// </summary>
   private NativeTab? _FindReusableTab(string projectPath, bool blankOnly)
   {
      NativeTab? best = null;
      foreach (var t in _nativeTabs)
      {
         var v = t.Session;
         if (v == null || !_SamePath(t.ProjectPath, projectPath)) continue;
         if (v.IsRunning || v.HasPendingPrompt) continue;
         if (blankOnly ? v.HasActiveSession : (v.HasActiveSession && v.HasDraftInput)) continue;
         if (best == null || t.ActivatedSeq > best.ActivatedSeq) best = t;
      }
      return best;
   }

   /// <summary>True when the project has a live session tab, shown or detached (sidebar highlight).</summary>
   private bool _HasTabFor(string projectPath)
   {
      foreach (var t in _SessionTabs())
         if (_SamePath(t.ProjectPath, projectPath)) return true;
      return false;
   }

   private bool _IsLiveTab(NativeTab tab) => _nativeTabs.Contains(tab) || _detachedTabs.Contains(tab);

   // -- open / activate / close -------------------------------------------------

   /// <summary>
   /// Open a session tab for a project.
   ///
   /// With a <paramref name="resumeSessionId"/>: a session that is already
   /// live (in the strip or detached) is focused, never opened twice.
   /// Otherwise it is loaded into the project's idle tab if there is one, so
   /// that browsing the history does not pile up tabs, and into a new tab if
   /// every tab of the project is busy (or <paramref name="newTab"/> asks for
   /// one).
   ///
   /// Without one (a fresh session): an existing empty tab of the project is
   /// focused, else a new tab is opened. A tab holding a session is never
   /// taken over for it.
   /// </summary>
   private void OpenNativeTab(string dir, Agents.Native.NativeAgent agent, string? resumeSessionId,
                              bool newTab = false)
   {
      bool resume = !string.IsNullOrWhiteSpace(resumeSessionId);
      if (resume)
      {
         var open = _FindTabForSession(dir, resumeSessionId!);
         if (open != null)
         {
            if (_detachedTabs.Contains(open)) _ReattachTab(open);
            else                              ActivateNativeTab(open);
            return;
         }
      }

      var reuse = newTab ? null : _FindReusableTab(dir, blankOnly: !resume);
      if (reuse != null)
      {
         if (resume)
         {
            // Swap in place. The outgoing session's grouped viewers belong to
            // a loop that Configure->Reset is about to drop, so they go first
            // - same teardown a tab close does.
            _DestroyChildTabs(reuse);
            reuse.Session!.Configure(agent, dir, _settingsStore, resumeSessionId);
            // The session we just left may be new to the picker's list; the
            // ActivateNativeTab below re-renders sidebar and strip.
            _InvalidateSessionCache(dir);
         }
         ActivateNativeTab(reuse);
         return;
      }

      var view = new NativeAgentView { IsVisible = false };
      var tab  = new NativeTab { ProjectPath = dir, Content = view, Session = view };

      // The view's own Close button ends the session for real - the strip's
      // "x" is the one that leaves a working agent running.
      view.SessionClosedByUser  += () => CloseNativeTab(tab, endSession: true);
      // Auto-named session: the pickers are showing a quote of the first
      // prompt and need to re-read the file to pick the caption up.
      view.SessionTitled        += () =>
      {
         _InvalidateSessionCache(tab.ProjectPath);
         _RefreshSessionPickers();
      };
      view.RunningChanged       += running => _OnTabRunningChanged(tab, running);
      view.PromptPendingChanged += _       => _OnTabActivityChanged(tab);
      view.SessionChanged       += ()      => _OnTabSessionChanged(tab);
      // Subagent runs get an optional grouped viewer tab. The event fires on
      // the parent loop's background thread — marshal before touching UI.
      view.SubagentStarted += run =>
         Dispatcher.UIThread.Post(() => OpenSubagentTab(tab, run));
      // Tool card "view" button (already UI thread): focus the run's viewer.
      view.SubagentViewerRequested += run => _FocusSubagentTab(tab, run);
      // Replayed card's "view" button: open the stored transcript.
      view.SubagentReplayRequested += (task, path, isWrite) => _OpenSubagentReplayTab(tab, task, path, isWrite);

      NativeHost.Children.Add(view);
      _nativeTabs.Add(tab);

      view.Configure(agent, dir, _settingsStore, resumeSessionId);
      // ActivateNativeTab → SetMainView → RebuildTabStrip creates the header.
      ActivateNativeTab(tab);
   }

   /// <summary>
   /// Open the grouped, closable viewer tab for a freshly started subagent
   /// run. Deliberately NOT focused — the user stays in the parent session
   /// watching the tool card; the tab is there to peek into.
   /// </summary>
   private void OpenSubagentTab(NativeTab parent, Agents.Native.SubagentRun run)
   {
      if (!_IsLiveTab(parent)) return; // parent closed in the interim

      var viewer = new SubagentViewer(run) { IsVisible = false };
      var tab = new NativeTab
      {
         ProjectPath = parent.ProjectPath,
         Content     = viewer,
         Viewer      = viewer,
         Run         = run,
         Parent      = parent,
      };
      viewer.RunCompleted += () => _UpdateTabBadge(tab);

      // Parent working in the background: the viewer starts out hidden, like
      // one the user closed, and is reopened from the parent tab's menu.
      if (_detachedTabs.Contains(parent))
      {
         NativeHost.Children.Add(viewer);
         parent.HiddenViewers.Add(tab);
         return;
      }

      // Insert directly behind the parent's existing viewer children so the
      // group stays visually contiguous in the strip.
      int idx = _nativeTabs.IndexOf(parent) + 1;
      while (idx < _nativeTabs.Count && ReferenceEquals(_nativeTabs[idx].Parent, parent))
         idx++;
      _nativeTabs.Insert(idx, tab);
      NativeHost.Children.Add(viewer);

      RebuildTabStrip();
   }

   /// <summary>
   /// Open (or refocus) a replay viewer for a stored subagent transcript —
   /// the "view" button on a resumed session's subagent card. Grouped
   /// under the parent like a live viewer, and focused immediately (the
   /// user asked for it explicitly).
   /// </summary>
   private void _OpenSubagentReplayTab(NativeTab parent, string task, string subFilePath, bool isWrite)
   {
      if (!_nativeTabs.Contains(parent)) return;

      // Already open (visible or hidden)? Focus instead of duplicating.
      foreach (var t in _nativeTabs)
         if (string.Equals(t.ViewerSource, subFilePath, StringComparison.OrdinalIgnoreCase))
         {
            ActivateNativeTab(t);
            return;
         }
      foreach (var hv in parent.HiddenViewers)
         if (string.Equals(hv.ViewerSource, subFilePath, StringComparison.OrdinalIgnoreCase))
         {
            _ReopenViewerTab(parent, hv);
            return;
         }

      var records = TranscriptStore.Read(subFilePath);
      var viewer  = new SubagentViewer(task, records, isWrite) { IsVisible = false };
      var tab = new NativeTab
      {
         ProjectPath  = parent.ProjectPath,
         Content      = viewer,
         Viewer       = viewer,
         Parent       = parent,
         ViewerTask   = task,
         ViewerSource = subFilePath,
      };

      int idx = _nativeTabs.IndexOf(parent) + 1;
      while (idx < _nativeTabs.Count && ReferenceEquals(_nativeTabs[idx].Parent, parent))
         idx++;
      _nativeTabs.Insert(idx, tab);
      NativeHost.Children.Add(viewer);

      ActivateNativeTab(tab);
   }

   private void ActivateNativeTab(NativeTab tab)
   {
      _activeTab = tab;
      tab.ActivatedSeq = ++_activationSeq;
      foreach (var t in _nativeTabs)
         t.Content.IsVisible = ReferenceEquals(t, tab);

      _selectedProjectPath = tab.ProjectPath;
      SetMainView(MainView.Native);
      RebuildSidebar();
      UpdateHeader();
   }

   /// <summary>
   /// Close a tab. A session whose agent is working (or waiting on a
   /// permission prompt) is detached instead - see <see cref="_DetachTab"/> -
   /// unless <paramref name="endSession"/> says the user asked for the end of
   /// the session itself.
   ///
   /// A real close ends the session (loop cancelled, pending permission
   /// prompt resolved as deny - both via <see cref="NativeAgentView.Reset"/>),
   /// detaches the view, and moves focus to a sensible neighbor. The session
   /// JSONL stays on disk, resumable from the project picker.
   /// </summary>
   private void CloseNativeTab(NativeTab tab, bool endSession = false)
   {
      if (!_nativeTabs.Contains(tab)) return; // already closed (Close button + reentry)

      // Child tabs hide rather than close - their work belongs to the parent
      // session and keeps running. Everything below assumes a session tab.
      if (tab.IsChild)
      {
         _HideViewerTab(tab);
         return;
      }

      if (!endSession && (tab.Session!.IsRunning || tab.Session.HasPendingPrompt))
      {
         _DetachTab(tab);
         return;
      }

      // If the user was sitting on this session or one of its viewers, the
      // fallback below must run even though the viewer is gone by then.
      bool wasActive = _IsActiveGroup(tab);

      _DestroyChildTabs(tab);

      // Reset is idempotent; when the close came from the view's own Close
      // button it already ran. For strip-"x" closes it does the actual work.
      tab.Session!.Reset();

      int idx = _nativeTabs.IndexOf(tab);
      _nativeTabs.Remove(tab);
      NativeHost.Children.Remove(tab.Content);
      TabStripPanel.Children.Remove(tab.Header);

      // Freshly-closed session must show up in the picker on next render.
      _InvalidateSessionCache(tab.ProjectPath);

      _AfterTabLeftStrip(tab, idx, wasActive);
   }

   /// <summary>
   /// Take a busy session tab out of the strip without ending the session:
   /// the view stays in the host (hidden) with its loop, gate and connections
   /// intact, so the agent keeps working and a permission prompt keeps
   /// waiting. Its viewers go into the hidden list, where a closed viewer
   /// lives anyway. <see cref="_ReattachTab"/> is the way back.
   /// </summary>
   private void _DetachTab(NativeTab tab)
   {
      bool wasActive = _IsActiveGroup(tab);

      for (int i = _nativeTabs.Count - 1; i >= 0; i--)
      {
         var child = _nativeTabs[i];
         if (!ReferenceEquals(child.Parent, tab)) continue;
         _nativeTabs.RemoveAt(i);
         TabStripPanel.Children.Remove(child.Header);
         child.Content.IsVisible = false;
         tab.HiddenViewers.Add(child);
      }

      int idx = _nativeTabs.IndexOf(tab);
      _nativeTabs.Remove(tab);
      TabStripPanel.Children.Remove(tab.Header);
      tab.Content.IsVisible = false;
      _detachedTabs.Add(tab);

      _AfterTabLeftStrip(tab, idx, wasActive);
   }

   /// <summary>Put a detached session tab back at the end of the strip and focus it.</summary>
   private void _ReattachTab(NativeTab tab)
   {
      if (!_detachedTabs.Remove(tab)) return;
      _nativeTabs.Add(tab);
      ActivateNativeTab(tab);
   }

   /// <summary>True when the active tab is this session tab or one of its viewers.</summary>
   private bool _IsActiveGroup(NativeTab tab) =>
      ReferenceEquals(_activeTab, tab) ||
      (_activeTab != null && ReferenceEquals(_activeTab.Parent, tab));

   /// <summary>
   /// Shared tail of close and detach: pick what to show instead of a tab
   /// that just left the strip at <paramref name="idx"/>, and re-render.
   /// </summary>
   private void _AfterTabLeftStrip(NativeTab tab, int idx, bool wasActive)
   {
      if (wasActive)
      {
         _activeTab = null;
         if (_nativeTabs.Count > 0)
         {
            ActivateNativeTab(_nativeTabs[Math.Min(idx, _nativeTabs.Count - 1)]);
            return;
         }
         // Last tab gone: fall back to the picker for its project (matches
         // the pre-tab close behaviour).
         _selectedProjectPath = tab.ProjectPath;
         RebuildSessionsView();
         SetMainView(MainView.Sessions);
      }

      RebuildTabStrip();
      RebuildSidebar();
      UpdateHeader();
   }

   // -- activity ----------------------------------------------------------------

   private static SessionActivity _ActivityOf(NativeTab tab)
   {
      var v = tab.Session;
      if (v == null)          return SessionActivity.None;
      if (v.HasPendingPrompt) return SessionActivity.Prompt;
      if (v.IsRunning)        return SessionActivity.Working;
      return tab.Unseen ? SessionActivity.Unseen : SessionActivity.None;
   }

   /// <summary>
   /// Activity of one stored session, or - with a null
   /// <paramref name="sessionId"/> - the most urgent one among all of the
   /// project's live sessions.
   /// </summary>
   private SessionActivity _ActivityFor(string projectPath, string? sessionId)
   {
      var best = SessionActivity.None;
      foreach (var t in _SessionTabs())
      {
         if (!_SamePath(t.ProjectPath, projectPath)) continue;
         if (sessionId != null &&
             !string.Equals(t.Session!.CurrentSessionId, sessionId, StringComparison.Ordinal))
            continue;
         var a = _ActivityOf(t);
         if (a > best) best = a;
      }
      return best;
   }

   /// <summary>True while the user has this session tab in front of them.</summary>
   private bool _IsWatching(NativeTab tab) =>
      _view == MainView.Native && ReferenceEquals(_activeTab, tab);

   private void _OnTabRunningChanged(NativeTab tab, bool running)
   {
      // A run cancelled by a close unwinds after its tab is gone.
      if (!_IsLiveTab(tab)) return;

      if (!running)
      {
         if (!_IsWatching(tab)) tab.Unseen = true;
         // The run moved the session's last-used time and context size, and a
         // first run is what gives a new session its label.
         _InvalidateSessionCache(tab.ProjectPath);
         _RefreshSessionPickers();
      }
      _OnTabActivityChanged(tab);
   }

   private void _OnTabActivityChanged(NativeTab tab)
   {
      _UpdateTabBadge(tab);
      _RefreshActivityGlyphs();
   }

   /// <summary>
   /// The view now holds another session (first send of a new one, a resume,
   /// a fork). Posted rather than run inline: it fires from inside
   /// <see cref="NativeAgentView.Configure"/>, before the tab is in place.
   /// </summary>
   private void _OnTabSessionChanged(NativeTab tab)
   {
      Dispatcher.UIThread.Post(() =>
      {
         if (!_IsLiveTab(tab)) return;
         _InvalidateSessionCache(tab.ProjectPath);
         RebuildTabStrip();
         _RefreshSessionPickers();
      });
   }

   /// <summary>
   /// Label of the session a tab holds: the name the pickers last showed for
   /// it, else a quote of its first prompt, the same fallback they use.
   /// </summary>
   private string _SessionTitle(NativeTab tab)
   {
      var view = tab.Session;
      if (view == null) return "";
      var id = view.CurrentSessionId;
      if (id != null && _sessionTitles.TryGetValue(id, out var known) && !string.IsNullOrWhiteSpace(known))
         return known;
      var prompt = view.FirstPromptText;
      return string.IsNullOrWhiteSpace(prompt) ? "new session" : _OneLine(prompt.Trim(), 60);
   }

   /// <summary>Remember the labels of an enumeration result for the tab strip.</summary>
   private void _NoteSessionTitles(IReadOnlyList<Agents.AgentSession> sessions)
   {
      foreach (var s in sessions)
      {
         // A title equal to the id is the "nothing to name it from yet"
         // fallback - the tab's own first-prompt quote beats that.
         if (string.Equals(s.Title, s.Id, StringComparison.Ordinal)) _sessionTitles.Remove(s.Id);
         else                                                        _sessionTitles[s.Id] = s.Title;
      }
   }

   // Session id -> label, as last enumerated by either picker.
   private readonly Dictionary<string, string> _sessionTitles = new(StringComparer.Ordinal);

   /// <summary>
   /// Take a session tab's grouped viewers down — visible and hidden alike.
   /// Their runs die with the session's loop anyway (Reset cancels it), and
   /// a rebind to another session leaves them pointing at nothing.
   /// </summary>
   private void _DestroyChildTabs(NativeTab tab)
   {
      for (int i = _nativeTabs.Count - 1; i >= 0; i--)
         if (ReferenceEquals(_nativeTabs[i].Parent, tab))
            _DestroyViewerTab(_nativeTabs[i]);
      foreach (var hv in new List<NativeTab>(tab.HiddenViewers))
         _DestroyViewerTab(hv);
   }

   /// <summary>Drop every cached session list for a project so the pickers re-read from disk.</summary>
   private void _InvalidateSessionCache(string projectPath)
   {
      var stale = new List<(string agentId, string path)>();
      foreach (var k in _sessionCache.Keys)
         if (string.Equals(k.path, projectPath, StringComparison.OrdinalIgnoreCase))
            stale.Add(k);
      foreach (var k in stale) _sessionCache.Remove(k);
   }

   /// <summary>
   /// Hide a subagent viewer tab: drop it from the strip but keep the viewer
   /// alive and subscribed, so its transcript keeps accumulating and the tab
   /// can be reopened losslessly from the parent session tab's context menu.
   /// The run itself is untouched either way — it belongs to the parent
   /// session's tool call and keeps executing.
   /// </summary>
   private void _HideViewerTab(NativeTab tab)
   {
      if (!_nativeTabs.Contains(tab)) return;

      _nativeTabs.Remove(tab);
      TabStripPanel.Children.Remove(tab.Header);
      tab.Content.IsVisible = false;
      tab.Parent?.HiddenViewers.Add(tab);

      if (ReferenceEquals(_activeTab, tab))
      {
         _activeTab = null;
         // The parent session tab always outlives its viewers (session close
         // destroys children first), so fall back to it.
         if (tab.Parent != null && _nativeTabs.Contains(tab.Parent))
         {
            ActivateNativeTab(tab.Parent);
            return;
         }
         SetMainView(MainView.Sessions);
      }
      RebuildTabStrip();
      UpdateHeader();
   }

   /// <summary>
   /// Bring a run's viewer tab to front: activate it when visible, reopen it
   /// when hidden. No-op if the viewer no longer exists (can only happen
   /// after its session closed — and the card's button dies with it).
   /// </summary>
   private void _FocusSubagentTab(NativeTab parent, Agents.Native.SubagentRun run)
   {
      foreach (var t in _nativeTabs)
         if (ReferenceEquals(t.Run, run))
         {
            ActivateNativeTab(t);
            return;
         }
      foreach (var hv in parent.HiddenViewers)
         if (ReferenceEquals(hv.Run, run))
         {
            _ReopenViewerTab(parent, hv);
            return;
         }
   }

   /// <summary>Reinsert a hidden viewer tab behind its parent's group and focus it.</summary>
   private void _ReopenViewerTab(NativeTab parent, NativeTab tab)
   {
      if (!parent.HiddenViewers.Remove(tab)) return;

      int idx = _nativeTabs.IndexOf(parent) + 1;
      while (idx < _nativeTabs.Count && ReferenceEquals(_nativeTabs[idx].Parent, parent))
         idx++;
      _nativeTabs.Insert(idx, tab);
      ActivateNativeTab(tab);
   }

   /// <summary>
   /// Really tear a viewer down (session close only): unsubscribe from the
   /// run and detach the control, whether the tab was visible or hidden.
   /// </summary>
   private void _DestroyViewerTab(NativeTab tab)
   {
      tab.Viewer?.Detach();
      _nativeTabs.Remove(tab);
      tab.Parent?.HiddenViewers.Remove(tab);
      NativeHost.Children.Remove(tab.Content);
      TabStripPanel.Children.Remove(tab.Header);
   }

   // -- strip rendering ----------------------------------------------------------

   /// <summary>
   /// Rebuild the whole strip: one header per tab, in open order. Cheap
   /// enough to run on any tab/view change; per-tab badge updates go through
   /// <see cref="_UpdateTabBadge"/> without a rebuild.
   /// </summary>
   private void RebuildTabStrip()
   {
      TabStripPanel.Children.Clear();

      foreach (var tab in _nativeTabs)
      {
         _BuildTabHeader(tab);
         TabStripPanel.Children.Add(tab.Header);
      }
      _RefreshBackgroundButton();
   }

   private void _BuildTabHeader(NativeTab tab)
   {
      bool isActive = _view == MainView.Native && ReferenceEquals(tab, _activeTab);

      var badge = new TextBlock
      {
         Text              = "",
         FontSize          = 10,
         Width             = 12,
         VerticalAlignment = VerticalAlignment.Center,
      };

      bool isViewer = tab.IsChild;
      // Several tabs of one project: the project name alone no longer tells
      // them apart, so each also carries its session's label.
      bool shared = false;
      if (!isViewer)
         foreach (var t in _nativeTabs)
            if (t.Session != null && !ReferenceEquals(t, tab) && _SamePath(t.ProjectPath, tab.ProjectPath))
            {
               shared = true;
               break;
            }
      var label = new TextBlock
      {
         Text              = isViewer ? "⤷ subagent"
                                    : _projects.DisplayLabel(tab.ProjectPath)
                                      + (shared ? " · " + _SessionTitle(tab) : ""),
         FontSize          = isViewer ? 11 : 12,
         FontStyle         = isViewer ? FontStyle.Italic : FontStyle.Normal,
         FontWeight        = isActive ? FontWeight.SemiBold : FontWeight.Normal,
         Foreground        = isActive ? ThemeBrushes.Accent : ThemeBrushes.TextPrimary,
         VerticalAlignment = VerticalAlignment.Center,
         MaxWidth          = shared ? 240 : 160,
         TextTrimming      = TextTrimming.CharacterEllipsis,
      };

      var close = new TextBlock
      {
         Text              = "×",
         FontSize          = 13,
         Foreground        = ThemeBrushes.TextMuted,
         VerticalAlignment = VerticalAlignment.Center,
      };
      // The glyph alone is a ~7 px target. The hit area around it reaches the
      // tab's top, bottom and right edges (negative margins cancel the
      // header's padding) and a few px toward the label.
      var closeHit = new Border
      {
         Background = Brushes.Transparent,   // null would not be hit-testable
         Padding    = new Avalonia.Thickness(7, 0, 8, 0),
         Margin     = new Avalonia.Thickness(1, -6, -8, -6),
         Child      = close,
      };
      ToolTip.SetTip(closeHit, isViewer
         ? "Hide viewer (the subagent keeps running — reopen via right-click on the session tab)"
         : "Close tab (session stays resumable; an agent that is still working " +
           "keeps running in the background)");
      closeHit.PointerEntered += (_, _) => close.Foreground = ThemeBrushes.TextPrimary;
      closeHit.PointerExited  += (_, _) => close.Foreground = ThemeBrushes.TextMuted;
      closeHit.PointerPressed += (_, e) =>
      {
         CloseNativeTab(tab);
         e.Handled = true; // don't let the click also activate the tab
      };

      var row = new StackPanel { Orientation = Orientation.Horizontal };
      row.Children.Add(badge);
      row.Children.Add(label);
      row.Children.Add(closeHit);

      var header = new Border
      {
         // Sits on the bar's bottom edge; 6 px vertical padding fills most of
         // the 36 px bar, leaving a small gap above.
         Padding         = new Avalonia.Thickness(10, 6, 8, 6),
         CornerRadius    = new CornerRadius(4, 4, 0, 0),
         Background      = isActive ? ThemeBrushes.HoverBackground : Brushes.Transparent,
         BorderBrush     = isActive ? ThemeBrushes.Accent : ThemeBrushes.BorderColor,
         BorderThickness = new Avalonia.Thickness(1, 1, 1, 0),
         Cursor          = new Cursor(StandardCursorType.Hand),
         Child           = row,
      };
      ToolTip.SetTip(header, isViewer
         ? _OneLine(tab.Run?.TaskText ?? tab.ViewerTask ?? "subagent", 200)
         : tab.ProjectPath + " — " + _SessionTitle(tab));
      if (!isActive)
      {
         header.PointerEntered += (_, _) => header.Background = ThemeBrushes.HoverBackground;
         header.PointerExited  += (_, _) => header.Background = Brushes.Transparent;
      }
      header.PointerPressed += (_, e) =>
      {
         if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
            ActivateNativeTab(tab);
      };

      // Session tabs with hidden subagent viewers get a right-click menu to
      // reopen them. Rebuilt with the strip, so the list stays current.
      if (!isViewer && tab.HiddenViewers.Count > 0)
      {
         var menu = new ContextMenu();
         menu.Items.Add(MenuHeader("Reopen viewer"));
         foreach (var hv in tab.HiddenViewers)
         {
            var captured = hv;
            var state = captured.Run != null && !captured.Run.IsCompleted ? "  (running)" : "";
            var item = new MenuItem
            {
               Header = "⤷ " + _OneLine(captured.Run?.TaskText ?? captured.ViewerTask ?? "subagent", 60) + state,
            };
            item.Click += (_, _) => _ReopenViewerTab(tab, captured);
            menu.Items.Add(item);
         }
         header.ContextMenu = menu;
      }

      tab.Header = header;
      tab.Label  = label;
      tab.Badge  = badge;
      _UpdateTabBadge(tab);
   }

   /// <summary>
   /// Per-tab status glyph: pending permission prompt (needs the user) wins
   /// over busy. Updated in place — no strip rebuild.
   /// </summary>
   private void _UpdateTabBadge(NativeTab tab)
   {
      if (tab.Badge == null) return;

      if (tab.Viewer != null)
      {
         if (tab.Run != null && !tab.Run.IsCompleted)
         {
            tab.Badge.Text       = "●";
            tab.Badge.Foreground = ThemeBrushes.Accent;
            ToolTip.SetTip(tab.Badge, "Subagent working");
         }
         else
         {
            tab.Badge.Text = "";
         }
         return;
      }

      // Everything past here is a session tab. Child tabs MUST return above —
      // Session is null on them, and falling through here is a null deref.
      if (tab.Session == null) return;

      if (tab.Session.HasPendingPrompt)
      {
         tab.Badge.Text       = "⚠";
         tab.Badge.Foreground = Brushes.Gold;
         ToolTip.SetTip(tab.Badge, "Waiting for permission");
      }
      else if (tab.Session.IsRunning)
      {
         tab.Badge.Text       = "●";
         tab.Badge.Foreground = ThemeBrushes.Accent;
         ToolTip.SetTip(tab.Badge, "Agent working");
      }
      else if (tab.Unseen)
      {
         tab.Badge.Text       = "○";
         tab.Badge.Foreground = ThemeBrushes.Accent;
         ToolTip.SetTip(tab.Badge, "Agent finished - not looked at yet");
      }
      else
      {
         tab.Badge.Text = "";
      }
   }

   // -- activity glyphs ---------------------------------------------------------

   /// <summary>
   /// A status glyph in one of the pickers, registered so a change of state
   /// updates it in place - rebuilding a picker would re-enumerate sessions
   /// and drop an open context menu for what is a one-character change.
   /// </summary>
   private sealed class ActivityGlyph
   {
      public string    ProjectPath = "";
      public string?   SessionId;            // null: roll-up over the project
      public TextBlock Glyph       = null!;
      public bool      Collapse;             // take no room while idle
   }

   // Width of the fixed status column at the left edge of sidebar rows. Fixed,
   // and outside the fork indentation, so the glyph sits in one place for
   // every row whatever its caption length or depth.
   private const double ACTIVITY_GUTTER = 12;

   // Cleared by RebuildSidebar / RebuildSessionsView, which drop the controls.
   private readonly List<ActivityGlyph> _sidebarGlyphs = new();
   private readonly List<ActivityGlyph> _cardGlyphs    = new();

   private TextBlock _NewActivityGlyph(List<ActivityGlyph> registry, string projectPath,
                                       string? sessionId, bool collapse)
   {
      var glyph = new TextBlock
      {
         FontSize          = 10,
         Width             = ACTIVITY_GUTTER,
         TextAlignment     = TextAlignment.Center,
         VerticalAlignment = VerticalAlignment.Center,
      };
      registry.Add(new ActivityGlyph
      {
         ProjectPath = projectPath,
         SessionId   = sessionId,
         Glyph       = glyph,
         Collapse    = collapse,
      });
      _ApplyActivity(glyph, _ActivityFor(projectPath, sessionId), collapse);
      return glyph;
   }

   private static string _ActivityGlyphText(SessionActivity activity) => activity switch
   {
      SessionActivity.Prompt  => "⚠",
      SessionActivity.Working => "●",
      SessionActivity.Unseen  => "○",
      _                       => "",
   };

   private static void _ApplyActivity(TextBlock glyph, SessionActivity activity, bool collapse)
   {
      glyph.Text       = _ActivityGlyphText(activity);
      glyph.Foreground = activity == SessionActivity.Prompt ? Brushes.Gold : ThemeBrushes.Accent;
      ToolTip.SetTip(glyph, activity switch
      {
         SessionActivity.Prompt  => "Waiting for permission",
         SessionActivity.Working => "Agent working",
         SessionActivity.Unseen  => "Agent finished - not looked at yet",
         _                       => null,
      });
      if (collapse) glyph.IsVisible = activity != SessionActivity.None;
   }

   /// <summary>Bring every status glyph on screen in line with the tabs' state.</summary>
   private void _RefreshActivityGlyphs()
   {
      foreach (var g in _sidebarGlyphs)
         _ApplyActivity(g.Glyph, _ActivityFor(g.ProjectPath, g.SessionId), g.Collapse);
      foreach (var g in _cardGlyphs)
         _ApplyActivity(g.Glyph, _ActivityFor(g.ProjectPath, g.SessionId), g.Collapse);
      _RefreshBackgroundButton();
   }

   // -- background sessions -----------------------------------------------------

   /// <summary>
   /// The tab bar's button for detached sessions: the one place that shows
   /// them whatever the sidebar happens to be listing, so a background agent
   /// stuck on a permission prompt cannot go unnoticed.
   /// </summary>
   private void _RefreshBackgroundButton()
   {
      BtnBackground.IsVisible = _detachedTabs.Count > 0;
      if (_detachedTabs.Count == 0) return;

      var worst = SessionActivity.None;
      foreach (var t in _detachedTabs)
      {
         var a = _ActivityOf(t);
         if (a > worst) worst = a;
      }
      var glyph = _ActivityGlyphText(worst);
      BtnBackground.Content    = (glyph.Length > 0 ? glyph + " " : "") + _detachedTabs.Count + " in background";
      BtnBackground.Foreground = worst == SessionActivity.Prompt ? Brushes.Gold : ThemeBrushes.TextPrimary;
   }

   private void BtnBackground_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
   {
      if (_detachedTabs.Count == 0) return;

      var menu = new ContextMenu();
      menu.Items.Add(MenuHeader("Sessions in the background"));
      foreach (var t in _detachedTabs)
      {
         var captured = t;
         var glyph    = _ActivityGlyphText(_ActivityOf(t));
         var item = new MenuItem
         {
            Header = (glyph.Length > 0 ? glyph + " " : "")
                     + _projects.DisplayLabel(t.ProjectPath) + " · " + _SessionTitle(t),
         };
         item.Click += (_, _) => _ReattachTab(captured);
         menu.Items.Add(item);
      }
      menu.Open(BtnBackground);
   }

   private static string _OneLine(string s, int max)
   {
      var flat = s.Replace('\n', ' ').Replace('\r', ' ');
      return flat.Length <= max ? flat : flat.Substring(0, max) + "…";
   }
}
