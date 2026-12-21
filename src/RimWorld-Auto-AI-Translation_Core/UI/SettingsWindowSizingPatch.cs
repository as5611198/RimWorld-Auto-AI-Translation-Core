using HarmonyLib;
using RimWorld;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core
{
    internal static class SettingsWindowSizingPatch
    {
        private static readonly object Sync = new object();
        private static readonly FieldInfo ModField =
            AccessTools.Field(typeof(Dialog_ModSettings), "mod");
        private static readonly FieldInfo WindowListField =
            AccessTools.Field(typeof(WindowStack), "windows");
        private static bool _installed;
        private static bool _loggedAppliedSize;

        internal static void EnsureInstalled()
        {
            if (_installed) return;
            lock (Sync)
            {
                if (_installed) return;

                MethodInfo getter = AccessTools.PropertyGetter(
                    typeof(Dialog_ModSettings),
                    nameof(Dialog_ModSettings.InitialSize));
                MethodInfo postfix = AccessTools.Method(
                    typeof(SettingsWindowSizingPatch),
                    nameof(AfterGetInitialSize));
                MethodInfo drawContents = AccessTools.Method(
                    typeof(Dialog_ModSettings),
                    nameof(Dialog_ModSettings.DoWindowContents));
                MethodInfo drawPrefix = AccessTools.Method(
                    typeof(SettingsWindowSizingPatch),
                    nameof(BeforeDrawContents));
                MethodInfo tryRemoveWindow = AccessTools.Method(
                    typeof(WindowStack),
                    nameof(WindowStack.TryRemove),
                    new[] { typeof(Window), typeof(bool) });
                MethodInfo removePrefix = AccessTools.Method(
                    typeof(SettingsWindowSizingPatch),
                    nameof(BeforeRemoveWindow));
                MethodInfo acceptKey = AccessTools.Method(typeof(Window), nameof(Window.OnAcceptKeyPressed));
                MethodInfo acceptPrefix = AccessTools.Method(
                    typeof(SettingsWindowSizingPatch), nameof(BeforeAcceptKey));
                MethodInfo windowInput = AccessTools.Method(
                    typeof(WindowStack), nameof(WindowStack.HandleEventsHighPriority));
                MethodInfo inputPrefix = AccessTools.Method(
                    typeof(SettingsWindowSizingPatch), nameof(BeforeWindowInput));
                if (getter == null || postfix == null || drawContents == null ||
                    drawPrefix == null || ModField == null)
                {
                    Log.Warning("[AutoTranslationCore] Settings window layout patch was not installed: target members were not found.");
                    return;
                }

                Harmony harmony = new Harmony("MingYang.AutoTranslation.SettingsWindowSizing");
                harmony.Patch(getter, postfix: new HarmonyMethod(postfix));
                harmony.Patch(drawContents, prefix: new HarmonyMethod(drawPrefix));
                if (tryRemoveWindow != null && removePrefix != null && WindowListField != null)
                {
                    harmony.Patch(tryRemoveWindow, prefix: new HarmonyMethod(removePrefix));
                }
                else
                {
                    Log.Warning("[AutoTranslationCore] Child settings window cleanup patch was not installed: target members were not found.");
                }
                if (acceptKey != null && acceptPrefix != null)
                    harmony.Patch(acceptKey, prefix: new HarmonyMethod(acceptPrefix));
                else
                    Log.Warning("[AutoTranslationCore] Editor search key patch was not installed: target members were not found.");
                if (windowInput != null && inputPrefix != null)
                    harmony.Patch(windowInput, prefix: new HarmonyMethod(inputPrefix));
                _installed = true;
            }
        }

        private static void BeforeWindowInput(WindowStack __instance)
        {
            bool replaceShortcut = AutoTranslatorMod.IsWorkflowEditorReplaceShortcut();
            bool translationSearchFocused = false;
            if (!replaceShortcut && !AutoTranslatorMod.IsWorkflowEditorSearchEnter(out translationSearchFocused)) return;

            IList<Window> windows = __instance.Windows;
            for (int i = windows.Count - 1; i >= 0; i--)
            {
                Window window = windows[i];
                if (IsEditorHost(window))
                {
                    if (replaceShortcut)
                    {
                        if (AutoTranslatorMod.TryOpenWorkflowEditorReplacement()) Event.current.Use();
                    }
                    else
                        AutoTranslatorMod.HandleWorkflowEditorSearchEnter(translationSearchFocused);
                    return;
                }
                if (window.absorbInputAroundWindow) return;
            }
        }

        private static bool BeforeAcceptKey(Window __instance)
        {
            if (!IsEditorHost(__instance) ||
                !AutoTranslatorMod.IsWorkflowEditorSearchEnter(out bool translationSearchFocused)) return true;
            // While composing text the search field still owns Enter, even before it submits.
            AutoTranslatorMod.HandleWorkflowEditorSearchEnter(translationSearchFocused);
            return false;
        }

        private static bool IsEditorHost(Window window)
        {
            return window is MainTabWindow_AutoTranslator ||
                (window is Dialog_ModSettings settings && ModField.GetValue(settings) is AutoTranslatorMod);
        }

        private static void BeforeRemoveWindow(WindowStack __instance, Window __0)
        {
            try
            {
                Dialog_ModSettings settingsWindow = __0 as Dialog_ModSettings;
                if (settingsWindow == null) return;

                AutoTranslatorMod mod = ModField.GetValue(settingsWindow) as AutoTranslatorMod;
                if (mod == null) return;
                mod.HideApiKeys();

                IList openWindows = WindowListField.GetValue(__instance) as IList;
                if (openWindows == null) return;

                int settingsIndex = openWindows.IndexOf(settingsWindow);
                if (settingsIndex < 0 || settingsIndex >= openWindows.Count - 1) return;

                // A window above ATC's settings window was opened from that settings
                // session. Close the children from top to bottom before their owner is
                // removed, so an outside click cannot leave an orphaned modal behind.
                var childWindows = new List<Window>();
                for (int i = openWindows.Count - 1; i > settingsIndex; i--)
                {
                    Window child = openWindows[i] as Window;
                    if (child != null && child != settingsWindow)
                        childWindows.Add(child);
                }

                foreach (Window child in childWindows)
                    child.Close(false);
            }
            catch (Exception ex)
            {
                Log.Warning("[AutoTranslationCore] Closing child settings windows failed: " + ex.Message);
            }
        }

        private static void BeforeDrawContents(Dialog_ModSettings __instance, ref Rect inRect)
        {
            try
            {
                Mod mod = ModField.GetValue(__instance) as Mod;
                if (!(mod is AutoTranslatorMod)) return;

                // RimWorld's Dialog_ModSettings constructor forces both close controls on,
                // then DoWindowContents always reserves CloseButSize.y at the bottom. ATC
                // keeps the title-bar X and Escape, suppresses only the redundant bottom
                // button, and returns the reserved height to the mod content rectangle.
                __instance.doCloseButton = false;
                inRect.height += Window.CloseButSize.y;
            }
            catch (Exception ex)
            {
                Log.Warning("[AutoTranslationCore] Settings window content layout failed: " + ex.Message);
            }
        }

        private static void AfterGetInitialSize(Dialog_ModSettings __instance, ref Vector2 __result)
        {
            try
            {
                Mod mod = ModField.GetValue(__instance) as Mod;
                if (!(mod is AutoTranslatorMod)) return;

                SettingsWindowSize size = SettingsWindowSizePolicy.Resolve(
                    UI.screenWidth,
                    UI.screenHeight);
                __result = new Vector2(size.Width, size.Height);
                if (!_loggedAppliedSize)
                {
                    _loggedAppliedSize = true;
                    Log.Message(
                        "[AutoTranslationCore] Dynamic settings window size: " +
                        size.Width.ToString("0") + "x" + size.Height.ToString("0") +
                        " for logical screen " + UI.screenWidth + "x" + UI.screenHeight + ".");
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[AutoTranslationCore] Dynamic settings window sizing failed: " + ex.Message);
            }
        }
    }
}
