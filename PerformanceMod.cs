// Sea Power - Performance Mod (separate from every other mod)
//
// What it fixes: every time a ship is selected or right-clicked, the game builds new weapon menus for it.
// The torpedo menus go into the list WeaponEntry._torpedoEntries, and four times per second of game time
// the game works out the salvo sizes again for ALL of them. Old menus never leave that list, so every
// click makes the game a little slower. With time compression it happens up to 40 times per second.
//
// The same old menus also keep checking, in every single frame, whether the tick marks of their options
// (search depth, launch speed, seeker mode, layer) have to change.
//
// The fix: only the menus that can still be on the screen are worked out again, and the tick-mark checks
// of all the others are ended. An old menu is never shown again, the game builds a new one each time.
// Nothing else is changed: no weapons, no sensors, no AI, no save games.
namespace SeaPowerPerformance
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Reflection;
    using BepInEx;
    using BepInEx.Configuration;
    using HarmonyLib;
    using SeapowerUI.ViewModels;

    [BepInPlugin("local.seapower.performance", "Performance Mod", PerformancePlugin.Version)]
    public class PerformancePlugin : BaseUnityPlugin
    {
        // Seapower-Scripts.dll of Sea Power 0.9.3-261116
        private const string KnownBuild = "f8b0a944-adb6-4c08-bf6c-352196ebb729";
        internal const string Version = "0.2.2";
        private Harmony _harmony;

        private void Awake()
        {
            PerfLog.Init(Logger);
            Settings.Bind(Config);

            try { StartMod(); }
            catch (Exception ex)
            {
                // A game update changed something the fix needs. Take everything back and leave the game alone.
                if (_harmony != null) _harmony.UnpatchSelf();
                PerfLog.Write("The fix does not fit this game version. The mod is OFF. " + ex);
            }
        }

        // On its own, so that a class that no longer exists in the game is also caught above.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void StartMod()
        {
            string build = typeof(WeaponEntry).Module.ModuleVersionId.ToString();
            if (build != KnownBuild)
                PerfLog.Write("Game build " + build + " is not the one this mod was tested with. The mod runs if everything it needs is still there.");
            string missing = TorpedoMenus.Prepare();
            if (missing != "")
            {
                PerfLog.Write("Not found in the game: " + missing + ". The mod is OFF.");
                return;
            }
            _harmony = new Harmony("local.seapower.performance");
            _harmony.PatchAll(typeof(PerformancePlugin).Assembly);
            Overlay.Create();
            PerfLog.Write("Performance Mod " + Version + " loaded. Fix: " + (Settings.Fix.Value ? "ON" : "OFF"));
        }

        private void OnDestroy()
        {
            if (_harmony != null) _harmony.UnpatchSelf();
        }
    }

    internal static class Settings
    {
        public static ConfigEntry<bool> Fix, ShowLine;
        public static ConfigEntry<KeyboardShortcut> FixKey, LineKey;

        public static void Bind(ConfigFile c)
        {
            Fix = c.Bind("General", "TorpedoMenuFix", true, "Old weapon menus: no more salvo sizes and no more tick-mark checks. Menus that can still be on the screen work as always.");
            FixKey = c.Bind("General", "FixOnOffKey", new KeyboardShortcut(UnityEngine.KeyCode.F, UnityEngine.KeyCode.LeftControl, UnityEngine.KeyCode.LeftAlt), "Switches the fix on and off, also during a mission.");
            // A new name: versions up to 0.2.0 saved "ShowLine = true" on every PC, and the line should now start hidden.
            ShowLine = c.Bind("Display", "ShowFpsLine", false, "Shows one line with FPS, left-over menus and what they cost.");
            LineKey = c.Bind("Display", "ShowLineKey", new KeyboardShortcut(UnityEngine.KeyCode.L, UnityEngine.KeyCode.LeftControl, UnityEngine.KeyCode.LeftAlt), "Shows and hides the line.");
        }
    }

    internal static class PerfLog
    {
        private static BepInEx.Logging.ManualLogSource _src;
        private static string _file;

        public static void Init(BepInEx.Logging.ManualLogSource src)
        {
            _src = src;
            try
            {
                _file = Path.Combine(BepInEx.Paths.BepInExRootPath, "PerformanceMod-log.txt");
                if (File.Exists(_file)) File.Copy(_file, _file.Replace(".txt", ".previous.txt"), true);
                File.WriteAllText(_file, "");
            }
            catch (Exception) { _file = null; }
        }

        public static void Write(string s)
        {
            if (_src != null) _src.LogInfo(s);
            if (_file == null) return;
            try { File.AppendAllText(_file, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + s + "\r\n"); }
            catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------ the fix

    internal static class TorpedoMenus
    {
        // All torpedo menus that were built for one ship panel or one right-click menu.
        private sealed class Batch
        {
            public WeakReference Owner;
            public readonly List<WeakReference<WeaponEntry>> Entries = new List<WeakReference<WeaponEntry>>();
            public List<IDisposable> Checks;                           // tick-mark checks, null once they are ended
        }

        // The newest ones are always kept up to date: the open menu, and a few more to be on the safe side.
        private const int KeepNewest = 4;

        private static List<WeakReference<WeaponEntry>> _all;          // the game's own list
        private static Action<WeaponEntry> _refresh;                   // the game's own calculation
        private static readonly List<Batch> Batches = new List<Batch>();
        private static readonly HashSet<WeakReference<WeaponEntry>> Known = new HashSet<WeakReference<WeaponEntry>>();
        private static FieldInfo _ship;                                // the ship a menu belongs to
        private static int _errors, _inARow, _pruneAt = 64;
        private static float _pausedUntil = -1f, _nextAt = -1f;
        private static List<IDisposable> _collecting;                  // only while the game builds the weapons of a ship

        // For the display and the log.
        public static int Count { get { return _all == null ? 0 : _all.Count; } }
        public static int PanelsBuilt, PanelsClosed, Checks, ChecksEnded;
        public static double Milliseconds;
        public static int Runs, LastRefreshed;
        public static bool Skipped;                                    // this time nothing had to be worked out yet

        private static bool Paused { get { return UnityEngine.Time.unscaledTime < _pausedUntil; } }
        public static string Status { get { return !Settings.Fix.Value ? "OFF" : Paused ? "PAUSED (error)" : "ON"; } }

        // The menu itself is gone, or its ship is: sunk, landed, or part of a mission that has ended.
        private static bool Alive(WeakReference<WeaponEntry> w, out WeaponEntry e)
        {
            return w.TryGetTarget(out e) && (_ship.GetValue(e) as UnityEngine.Object) != null;
        }

        // Returns what is missing, or "".
        public static string Prepare()
        {
            FieldInfo list = AccessTools.Field(typeof(WeaponEntry), "_torpedoEntries");
            if (list == null) return "WeaponEntry._torpedoEntries";
            _all = list.GetValue(null) as List<WeakReference<WeaponEntry>>;
            if (_all == null) return "the content of WeaponEntry._torpedoEntries";
            MethodInfo one = AccessTools.DeclaredMethod(typeof(WeaponEntry), "RefreshTorpedoSalvoCommands");
            if (one == null) return "WeaponEntry.RefreshTorpedoSalvoCommands";
            _refresh = (Action<WeaponEntry>)Delegate.CreateDelegate(typeof(Action<WeaponEntry>), one);
            if (AccessTools.DeclaredMethod(typeof(WeaponEntry), "RefreshTorpedoEntries") == null) return "WeaponEntry.RefreshTorpedoEntries";
            if (AccessTools.DeclaredMethod(typeof(ObjectEffectorsViewModel), "CreateWeaponsMenuItems") == null) return "ObjectEffectorsViewModel.CreateWeaponsMenuItems";
            _ship = AccessTools.Field(typeof(WeaponEntry), "objectBase");
            if (_ship == null) return "WeaponEntry.objectBase";
            if (PatchTickChecks.Find().Count == 0) return "the tick-mark checks of WeaponEntry";
            return "";
        }

        public static void Building() { _collecting = new List<IDisposable>(); }

        // A tick-mark check has just been started. Outside of a ship's weapon menus it is left alone.
        public static void CheckStarted(IDisposable check)
        {
            if (_collecting != null && check != null) _collecting.Add(check);
        }

        // The game adds new menus at the end of its list while it builds the weapons of one ship.
        public static void Built(ObjectEffectorsViewModel owner, int before)
        {
            List<IDisposable> checks = _collecting;
            _collecting = null;
            if (_all == null || before < 0) return;
            bool some = checks != null && checks.Count > 0;
            if (before >= _all.Count && !some) return;
            Batch b = new Batch { Owner = new WeakReference(owner) };
            for (int i = before; i < _all.Count; i++)
            {
                b.Entries.Add(_all[i]);
                Known.Add(_all[i]);
            }
            if (some) { b.Checks = checks; Checks += checks.Count; }
            Batches.Add(b);
            if (Batches.Count >= _pruneAt) Prune();
        }

        // Forget what the game itself has let go. Checks that still run are not forgotten.
        private static void Prune()
        {
            WeaponEntry e;
            for (int i = Batches.Count - 1; i >= 0; i--)
            {
                bool alive = Batches[i].Checks != null;
                if (!alive) foreach (WeakReference<WeaponEntry> w in Batches[i].Entries) if (Alive(w, out e)) { alive = true; break; }
                if (alive) continue;
                foreach (WeakReference<WeaponEntry> w in Batches[i].Entries) Known.Remove(w);
                Batches.RemoveAt(i);
            }
            _pruneAt = Math.Max(64, Batches.Count * 2);
        }

        // Ends the tick-mark checks of every menu that cannot be on the screen any more. Called a few times per second.
        // Does not depend on the other half of the fix: an error there never stops this.
        public static void EndOldChecks()
        {
            if (!Settings.Fix.Value || Checks == 0) return;
            ObjectEffectorsViewModel selected = null;
            try { selected = Selected(); }
            catch (Exception ex) { Failed(ex); }
            for (int i = Batches.Count - 1; i >= 0; i--)
            {
                List<IDisposable> checks = Batches[i].Checks;
                if (checks == null) continue;
                if (!ShipGone(Batches[i]) && (i >= Batches.Count - KeepNewest
                    || (selected != null && ReferenceEquals(Batches[i].Owner.Target, selected)))) continue;
                Batches[i].Checks = null;
                Checks -= checks.Count;
                ChecksEnded += checks.Count;
                foreach (IDisposable c in checks)
                {
                    try { c.Dispose(); }
                    catch (Exception ex) { Failed(ex); }
                }
            }
        }

        // True only when it is certain: the menu still exists and its ship does not.
        private static bool ShipGone(Batch b)
        {
            WeaponEntry e;
            foreach (WeakReference<WeaponEntry> w in b.Entries)
                if (w.TryGetTarget(out e)) return (_ship.GetValue(e) as UnityEngine.Object) == null;
            return false;
        }

        // Only the first errors are written down in full, the log must not grow without end.
        private static void Failed(Exception ex)
        {
            _errors++;
            if (_errors <= 10) PerfLog.Write("ERROR " + _errors + ": " + ex);
            else if (_errors % 100 == 0) PerfLog.Write("ERROR: " + _errors + " so far, the last one: " + ex.Message);
        }

        private static ObjectEffectorsViewModel Selected()
        {
            MainGameViewModel game = SeaPower.Globals._mainGameViewModel;
            if (game == null || game.SelectedViewModel == null) return null;
            ObjectBaseViewModel ship = game.SelectedViewModel.Value as ObjectBaseViewModel;
            return ship == null ? null : ship.ObjectEffectors;
        }

        // Instead of the game's own round through the whole list. False: let the game do it.
        public static bool RefreshUsed()
        {
            Skipped = false;
            if (_all == null) return false;
            float now = UnityEngine.Time.unscaledTime;
            bool use = Settings.Fix.Value && !Paused;
            // The game asks four times per second of GAME time, with time compression up to every frame.
            // Four to five times per second on the clock is enough for a menu.
            if (use && now < _nextAt) { Skipped = true; return true; }
            try
            {
                WeaponEntry e;
                _all.RemoveAll(Gone);                                  // also with the fix off, so that "Known" stays right
                if (!use) return false;
                if (_all.Count == 0) return false;                     // the game stops its timer itself
                _nextAt = now + 0.2f;

                int done = 0;
                int newest = Math.Max(0, Batches.Count - KeepNewest);
                for (int i = newest; i < Batches.Count; i++) done += Refresh(Batches[i]);

                ObjectEffectorsViewModel selected = Selected();
                if (selected != null)
                    for (int i = newest - 1; i >= 0; i--)
                        if (ReferenceEquals(Batches[i].Owner.Target, selected)) { done += Refresh(Batches[i]); break; }

                // Menus that were built in another way are treated as the game does.
                if (_all.Count > Known.Count)
                    for (int i = 0; i < _all.Count; i++)
                        if (!Known.Contains(_all[i]) && Alive(_all[i], out e)) done += RefreshOne(e);

                LastRefreshed = done;
                _inARow = 0;
                return true;
            }
            catch (Exception ex)
            {
                // Let the game do it this time. If it keeps failing, wait half a minute and try again.
                Failed(ex);
                if (++_inARow >= 5)
                {
                    _inARow = 0;
                    _pausedUntil = now + 30f;
                    PerfLog.Write("Five errors in a row: the fix pauses for 30 seconds.");
                }
                return false;
            }
        }

        // The same two reasons as in the game's own clean-up.
        private static bool Gone(WeakReference<WeaponEntry> w)
        {
            WeaponEntry e;
            if (Alive(w, out e)) return false;
            Known.Remove(w);
            return true;
        }

        private static int Refresh(Batch b)
        {
            int n = 0;
            WeaponEntry e;
            foreach (WeakReference<WeaponEntry> w in b.Entries)
                if (Alive(w, out e)) n += RefreshOne(e);
            return n;
        }

        // One menu with a problem must not stop the others.
        private static int RefreshOne(WeaponEntry e)
        {
            try { _refresh(e); return 1; }
            catch (Exception ex) { Failed(ex); return 0; }
        }
    }

    [HarmonyPatch(typeof(ObjectEffectorsViewModel), "CreateWeaponsMenuItems")]
    internal static class PatchBuildMenus
    {
        private static void Prefix(out int __state) { __state = TorpedoMenus.Count; TorpedoMenus.Building(); }
        private static void Postfix(ObjectEffectorsViewModel __instance, int __state) { TorpedoMenus.Built(__instance, __state); }
    }

    // The small functions inside WeaponEntry.GetSalvoCommands that start a check for every frame.
    [HarmonyPatch]
    internal static class PatchTickChecks
    {
        public static List<MethodBase> Find()
        {
            List<MethodBase> found = new List<MethodBase>();
            foreach (MethodInfo m in typeof(WeaponEntry).GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                if (m.Name.StartsWith("<GetSalvoCommands>g__Get", StringComparison.Ordinal) && m.ReturnType == typeof(UniRx.ReadOnlyReactiveProperty<bool>)
                    && (m.Name.Contains("Match|") || m.Name.Contains("Exists|"))) found.Add(m);
            return found;
        }

        private static IEnumerable<MethodBase> TargetMethods() { return Find(); }
        private static void Postfix(UniRx.ReadOnlyReactiveProperty<bool> __result) { TorpedoMenus.CheckStarted(__result); }
    }

    [HarmonyPatch(typeof(WeaponEntry), "RefreshTorpedoEntries")]
    internal static class PatchRefreshMenus
    {
        private static bool _ours;

        private static bool Prefix(out long __state)
        {
            __state = Stopwatch.GetTimestamp();
            _ours = TorpedoMenus.RefreshUsed();
            return !_ours;
        }

        // Runs in both cases, so the cost can be compared with the fix on and off.
        private static void Postfix(long __state)
        {
            TorpedoMenus.Milliseconds += (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
            if (!TorpedoMenus.Skipped) TorpedoMenus.Runs++;
            if (!_ours) TorpedoMenus.LastRefreshed = TorpedoMenus.Count;
        }
    }

    // Only counted: panels that are built and never closed.
    [HarmonyPatch(typeof(ObjectBaseViewModel), MethodType.Constructor, new Type[] { typeof(SeaPower.ObjectBase) })]
    internal static class PatchPanelBuilt
    {
        private static void Postfix() { TorpedoMenus.PanelsBuilt++; }
    }

    [HarmonyPatch(typeof(ObjectBaseViewModel), "Dispose")]
    internal static class PatchPanelClosed
    {
        private static void Postfix() { TorpedoMenus.PanelsClosed++; }
    }

    // ------------------------------------------------------------------ one line on the screen, and the log

    internal class Overlay : UnityEngine.MonoBehaviour
    {
        private static Overlay _me;
        private UnityEngine.GUIStyle _style;
        private string _text = "";
        private float _since, _logSince, _cleanSince, _noteUntil;
        private int _frames, _logFrames, _logRuns;
        private double _logMs;

        public static void Create()
        {
            if (_me != null) return;
            UnityEngine.GameObject g = new UnityEngine.GameObject("Performance Mod line");
            g.hideFlags = UnityEngine.HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(g);
            _me = g.AddComponent<Overlay>();
            _me.useGUILayout = false;
        }

        private static string N(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }

        private void Update()
        {
            float dt = UnityEngine.Time.unscaledDeltaTime;
            _frames++; _since += dt;
            _logFrames++; _logSince += dt;
            _cleanSince += dt;
            if (_cleanSince >= 0.25f) { _cleanSince = 0f; TorpedoMenus.EndOldChecks(); }
            if (_since >= 1f)
            {
                double ms = TorpedoMenus.Milliseconds;
                int runs = TorpedoMenus.Runs;
                TorpedoMenus.Milliseconds = 0;
                TorpedoMenus.Runs = 0;
                _logMs += ms;
                _logRuns += runs;
                _text = "FPS " + N(_frames / _since) + "   |   fix " + TorpedoMenus.Status
                    + "   |   torpedo menus " + TorpedoMenus.Count + ", worked out " + TorpedoMenus.LastRefreshed
                    + "   |   cost " + N(ms / _frames) + " ms per frame   |   tick checks " + TorpedoMenus.Checks;
                _frames = 0;
                _since = 0f;
            }
            if (_logSince >= 30f)
            {
                PerfLog.Write("FPS " + N(_logFrames / _logSince) + " | fix " + TorpedoMenus.Status
                    + " | torpedo menus " + TorpedoMenus.Count + ", worked out " + TorpedoMenus.LastRefreshed
                    + " | cost " + N(_logMs / _logFrames) + " ms per frame, " + N(_logRuns == 0 ? 0 : _logMs / _logRuns) + " ms each time, " + _logRuns + " times"
                    + " | tick checks running " + TorpedoMenus.Checks + ", ended " + TorpedoMenus.ChecksEnded
                    + " | ship panels built " + TorpedoMenus.PanelsBuilt + ", closed " + TorpedoMenus.PanelsClosed
                    + " | time compression " + N(SeaPower.GameTime.TimeCompression));
                _logFrames = 0; _logSince = 0f; _logMs = 0; _logRuns = 0;
            }
        }

        private static bool Pressed(UnityEngine.Event e, KeyboardShortcut k)
        {
            if (e.keyCode == UnityEngine.KeyCode.None || e.keyCode != k.MainKey) return false;
            bool ctrl = false, alt = false, shift = false;
            foreach (UnityEngine.KeyCode m in k.Modifiers)
            {
                if (m == UnityEngine.KeyCode.LeftControl || m == UnityEngine.KeyCode.RightControl) ctrl = true;
                if (m == UnityEngine.KeyCode.LeftAlt || m == UnityEngine.KeyCode.RightAlt) alt = true;
                if (m == UnityEngine.KeyCode.LeftShift || m == UnityEngine.KeyCode.RightShift) shift = true;
            }
            return e.control == ctrl && e.alt == alt && e.shift == shift;
        }

        private void OnGUI()
        {
            UnityEngine.Event e = UnityEngine.Event.current;
            if (e.type == UnityEngine.EventType.KeyDown)
            {
                if (Pressed(e, Settings.FixKey.Value))
                {
                    Settings.Fix.Value = !Settings.Fix.Value;
                    PerfLog.Write("fix switched " + (Settings.Fix.Value ? "ON" : "OFF"));
                    _noteUntil = UnityEngine.Time.unscaledTime + 3f;
                    e.Use();
                }
                else if (Pressed(e, Settings.LineKey.Value))
                {
                    Settings.ShowLine.Value = !Settings.ShowLine.Value;
                    e.Use();
                }
                return;
            }
            if (e.type != UnityEngine.EventType.Repaint || _text == "") return;
            // With the line hidden, the on/off key still answers for three seconds.
            bool note = !Settings.ShowLine.Value && UnityEngine.Time.unscaledTime < _noteUntil;
            if (!Settings.ShowLine.Value && !note) return;
            if (_style == null)
            {
                _style = new UnityEngine.GUIStyle(UnityEngine.GUI.skin.box);
                _style.fontSize = 15;
                _style.alignment = UnityEngine.TextAnchor.MiddleCenter;
                _style.normal.textColor = UnityEngine.Color.white;
            }
            float width = note ? 320f : 900f;
            UnityEngine.GUI.Box(new UnityEngine.Rect((UnityEngine.Screen.width - width) / 2f, 60f, width, 26f), note ? "Performance Mod: fix " + (Settings.Fix.Value ? "ON" : "OFF") : _text, _style);
        }
    }
}
