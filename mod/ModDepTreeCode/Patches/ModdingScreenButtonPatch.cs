using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.ModdingScreen;
using ModDepTree.Runtime;
using ModDepTree.UI;

namespace ModDepTree.Patches;

/// <summary>
/// Injects an idempotent native-styled "查看依赖树 / Dependency Tree" button into NModdingScreen
/// positioned in the open top-left slot above ModInfoContainer (x=1061..1315, y=24..72),
/// well clear of top-right ReleaseInfo (x=1614..1826, y=18..63).
/// </summary>
[HarmonyPatch(typeof(NModdingScreen), nameof(NModdingScreen.OnSubmenuOpened))]
internal static class ModdingScreenButtonPatch
{
    private const string ButtonNodeName = "ModDepTreeOpenButton";
    private const float FallbackLeft = 1061f;
    private const float ButtonWidth = 254f;
    private const float ButtonTop = 24f;
    private const float ButtonHeight = 48f;

    [HarmonyPostfix]
    private static void InjectDependencyTreeButton(NModdingScreen __instance)
    {
        try
        {
            if (__instance == null || !GodotObject.IsInstanceValid(__instance))
            {
                return;
            }

            bool zhs = ModDepLog.IsChinese();
            string labelText = zhs ? "查看依赖树 (F7)" : "Dependency Tree (F7)";
            string tooltip = zhs
                ? "查看所有已发现 Mod（含未启用/重复/失败）的完整依赖树与 PE AssemblyRefs 诊断"
                : "Inspect full dependency tree and static PE AssemblyRefs for all discovered mods";

            Button? existing = __instance.GetNodeOrNull<Button>(ButtonNodeName);
            if (existing != null && GodotObject.IsInstanceValid(existing))
            {
                existing.Text = labelText;
                existing.TooltipText = tooltip;
                return;
            }

            float left = FallbackLeft;
            if (__instance._modInfoContainer != null && GodotObject.IsInstanceValid(__instance._modInfoContainer))
            {
                float infoX = __instance._modInfoContainer.Position.X;
                if (infoX > 100f && infoX <= 1350f)
                {
                    left = infoX;
                }
            }

            var button = ModDepTreeStyle.CreateAccentButton(labelText);
            button.Name = ButtonNodeName;
            button.TooltipText = tooltip;
            button.AnchorLeft = 0f;
            button.AnchorRight = 0f;
            button.AnchorTop = 0f;
            button.AnchorBottom = 0f;
            button.OffsetLeft = left;
            button.OffsetTop = ButtonTop;
            button.OffsetRight = left + ButtonWidth;
            button.OffsetBottom = ButtonTop + ButtonHeight;
            button.CustomMinimumSize = new Vector2(ButtonWidth, ButtonHeight);
            button.Pressed += () =>
            {
                try
                {
                    ModDepTreeOverlay.ShowPanel(forceRefresh: true);
                }
                catch (Exception ex)
                {
                    ModDepLog.Error($"ModdingScreen button failed to open overlay: {ex}");
                }
            };

            __instance.AddChild(button);
        }
        catch (Exception ex)
        {
            ModDepLog.Error($"ModdingScreenButtonPatch failed (ignored): {ex}");
        }
    }
}

/// <summary>
/// Invalidates the cached mod snapshot whenever the player toggles a mod enabled/disabled
/// inside NModdingScreen so pending-restart badges and hover summaries stay accurate.
/// </summary>
[HarmonyPatch(typeof(NModdingScreen), nameof(NModdingScreen.OnModEnabledOrDisabled))]
internal static class ModdingScreenToggleInvalidatePatch
{
    [HarmonyPostfix]
    private static void InvalidateOnModToggled()
    {
        try
        {
            ModSnapshotCollector.InvalidateCache();
        }
        catch
        {
            // Ignore cache invalidation errors.
        }
    }
}
