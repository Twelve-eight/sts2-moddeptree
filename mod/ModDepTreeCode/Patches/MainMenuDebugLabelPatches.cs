using System;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Debug;
using ModDepTree.Core;
using ModDepTree.Runtime;
using ModDepTree.UI;

namespace ModDepTree.Patches;

internal static class MainMenuDebugLabelBinding
{
    private static readonly StringName ClickBoundMetaKey = new("moddeptree_click_bound");

    public static void SetMouseFilterIgnoreRecursive(Node? node)
    {
        if (node == null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        if (node is Control ctrl)
        {
            ctrl.MouseFilter = Control.MouseFilterEnum.Ignore;
        }

        int childCount = node.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            SetMouseFilterIgnoreRecursive(node.GetChild(i));
        }
    }

    public static void PositionHoverContainerAboveWarning(NDebugInfoLabelManager manager)
    {
        Control? container = manager._modWarningContainer;
        MegaLabel? warning = manager._moddedWarning;
        if (container == null || !GodotObject.IsInstanceValid(container))
        {
            return;
        }

        SetMouseFilterIgnoreRecursive(container);

        if (warning != null && GodotObject.IsInstanceValid(warning))
        {
            // Keep the hover popup above the multi-line bottom-right warning so it cannot overlap
            // _moddedWarning, preventing MouseExited flicker loops and swallowed left-clicks.
            container.OffsetBottom = Mathf.Min(-35f, -(warning.Size.Y + 18f));
        }
    }

    public static void EnsureClickInteraction(NDebugInfoLabelManager manager)
    {
        if (!manager.isMainMenu)
        {
            return;
        }

        SetMouseFilterIgnoreRecursive(manager._modWarningContainer);

        MegaLabel? warning = manager._moddedWarning;
        if (warning == null || !GodotObject.IsInstanceValid(warning))
        {
            return;
        }

        warning.MouseFilter = Control.MouseFilterEnum.Stop;
        warning.MouseDefaultCursorShape = Control.CursorShape.PointingHand;

        if (warning.HasMeta(ClickBoundMetaKey))
        {
            return;
        }

        warning.SetMeta(ClickBoundMetaKey, true);
        warning.GuiInput += ev =>
        {
            try
            {
                if (ev is InputEventMouseButton mb &&
                    mb.Pressed &&
                    mb.ButtonIndex == MouseButton.Left)
                {
                    if (manager._modWarningContainer != null && GodotObject.IsInstanceValid(manager._modWarningContainer))
                    {
                        manager._modWarningContainer.Visible = false;
                    }
                    ModDepTreeOverlay.ShowPanel(forceRefresh: true);
                    warning.AcceptEvent();
                }
            }
            catch (Exception ex)
            {
                ModDepLog.Error($"Main-menu modded warning click handler failed: {ex}");
            }
        };
    }
}

[HarmonyPatch(typeof(NDebugInfoLabelManager), nameof(NDebugInfoLabelManager._Ready))]
internal static class MainMenuDebugLabelReadyPatch
{
    [HarmonyPostfix]
    private static void BindClickOnReady(NDebugInfoLabelManager __instance)
    {
        try
        {
            MainMenuDebugLabelBinding.EnsureClickInteraction(__instance);
        }
        catch (Exception ex)
        {
            ModDepLog.Error($"MainMenuDebugLabelReadyPatch failed (ignored): {ex}");
        }
    }
}

/// <summary>
/// Appends the gameplay=1 mod count line to the main-menu bottom-right modded warning label,
/// running after BaseLib and MpConfigSync and sharing the \u200B zero-width space idempotency marker
/// so co-installation never produces duplicate lines.
/// </summary>
[HarmonyPatch(typeof(NDebugInfoLabelManager), "UpdateText")]
internal static class MainMenuDebugLabelUpdateTextPatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    [HarmonyAfter("BaseLib", "MpConfigSync")]
    private static void AppendGameplayModCount(NDebugInfoLabelManager __instance)
    {
        try
        {
            if (!__instance.isMainMenu || !ModManager.IsRunningModded())
            {
                return;
            }

            MainMenuDebugLabelBinding.EnsureClickInteraction(__instance);

            MegaLabel? label = __instance._moddedWarning;
            if (label == null || !GodotObject.IsInstanceValid(label) || !label.Visible)
            {
                return;
            }

            string current = label.Text ?? string.Empty;
            int gameplayCount = MainMenuSummaryFormatter.CountGameplayRelevantMods(
                ModManager.GetLoadedMods().Select(static m => (bool?)(m.manifest?.affectsGameplay)));

            string updated = MainMenuSummaryFormatter.AppendGameplayCountLine(
                current,
                gameplayCount,
                ModDepLog.IsChinese());

            if (!string.Equals(updated, current, StringComparison.Ordinal))
            {
                label.SetTextAutoSize(updated);
            }
        }
        catch (Exception ex)
        {
            ModDepLog.Error($"MainMenuDebugLabelUpdateTextPatch failed (ignored): {ex}");
        }
    }
}

/// <summary>
/// Enhances the main-menu hover tooltip (_modWarningLabel MegaRichTextLabel) with cleanly separated
/// gameplay=1 and gameplay=0 mod lists, preserved engine errors, inactive/failed counts, and click/F7 hint.
/// </summary>
[HarmonyPatch(typeof(NDebugInfoLabelManager), "OnModdedWarningHovered")]
internal static class MainMenuDebugLabelHoverPatch
{
    [HarmonyPostfix]
    private static void EnhanceHoverSummary(NDebugInfoLabelManager __instance)
    {
        try
        {
            if (!__instance.isMainMenu)
            {
                return;
            }

            MainMenuDebugLabelBinding.PositionHoverContainerAboveWarning(__instance);

            MegaRichTextLabel? richLabel = __instance._modWarningLabel;
            if (richLabel == null || !GodotObject.IsInstanceValid(richLabel))
            {
                return;
            }

            ModGraphReport report = ModSnapshotCollector.GetReport(forceRefresh: false);
            string bbcode = MainMenuSummaryFormatter.BuildHoverSummaryBbcode(report, ModDepLog.IsChinese());

            richLabel.BbcodeEnabled = true;
            richLabel.Text = bbcode;
        }
        catch (Exception ex)
        {
            ModDepLog.Error($"MainMenuDebugLabelHoverPatch failed (ignored): {ex}");
        }
    }
}
