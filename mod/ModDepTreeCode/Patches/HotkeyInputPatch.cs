using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Debug;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.ModdingScreen;
using ModDepTree.UI;

namespace ModDepTree.Patches;

/// <summary>
/// Global hotkey handler:
/// - Swallows trailing key-release events for keys that just dismissed ModDepTreeOverlay.
/// - Delegates Esc/F7 while ModDepTreeOverlay is open to the overlay's single handler.
/// - Opens ModDepTreeOverlay on F7 only when on the main menu / modding screen and neither
///   the dev console, a modal dialog, nor a text input editor is active.
/// </summary>
[HarmonyPatch(typeof(NGame), nameof(NGame._Input))]
internal static class HotkeyInputPatch
{
    [HarmonyPrefix]
    private static bool HandleHotkeys(NGame __instance, InputEvent inputEvent)
    {
        try
        {
            if (inputEvent is not InputEventKey keyEv)
            {
                return true;
            }

            // Swallow the paired Key Release of the Esc/F7 press that just closed the overlay
            // so underlying NModdingScreen / NHotkeyManager release bindings never fire.
            if (!keyEv.Pressed)
            {
                if (ModDepTreeOverlay.TryConsumeSwallowedKeyRelease(keyEv))
                {
                    __instance.GetViewport()?.SetInputAsHandled();
                    return false;
                }
                return true;
            }

            if (keyEv.Echo)
            {
                return true;
            }

            if (ModDepTreeOverlay.IsOpen)
            {
                if (ModDepTreeOverlay.TryHandleOpenHotkey(keyEv, __instance.GetViewport()))
                {
                    return false;
                }
                return true;
            }

            if (keyEv.Keycode == Key.F7 && CanOpenWithHotkey(__instance))
            {
                ModDepTreeOverlay.ShowPanel(forceRefresh: true);
                __instance.GetViewport()?.SetInputAsHandled();
                return false;
            }
        }
        catch (Exception ex)
        {
            ModDepLog.Error($"HotkeyInputPatch error (ignored): {ex}");
        }

        return true;
    }

    private static bool CanOpenWithHotkey(NGame game)
    {
        if (NDevConsole.IsConsoleVisible)
        {
            return false;
        }

        if (NModalContainer.Instance?.OpenModal != null)
        {
            return false;
        }

        Control? focused = game.GetViewport()?.GuiGetFocusOwner();
        if (focused != null && GodotObject.IsInstanceValid(focused))
        {
            if (focused is LineEdit le && le.IsEditing()) return false;
            if (focused is NMegaTextEdit mte && mte.IsEditing()) return false;
            if (focused is TextEdit te && te.Editable) return false;
        }

        if (game.MainMenu != null && GodotObject.IsInstanceValid(game.MainMenu))
        {
            return true;
        }

        return HasVisibleModdingScreen(game);
    }

    private static bool HasVisibleModdingScreen(Node root)
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is NModdingScreen screen && screen.Visible)
            {
                return true;
            }
            if (child.GetChildCount() > 0 && HasVisibleModdingScreen(child))
            {
                return true;
            }
        }
        return false;
    }
}
