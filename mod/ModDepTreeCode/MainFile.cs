using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using ModDepTree.Patches;
using ModDepTree.Runtime;

namespace ModDepTree;

[ModInitializer(nameof(Initialize))]
public partial class MainFile : Node
{
    public const string ModId = "ModDepTree";
    public const string ModVersion = "1.1.0";

    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;

        try
        {
            var harmony = new Harmony(ModId);
            Type[] patchTypes =
            {
                typeof(MainMenuDebugLabelReadyPatch),
                typeof(MainMenuDebugLabelUpdateTextPatch),
                typeof(MainMenuDebugLabelHoverPatch),
                typeof(ModdingScreenButtonPatch),
                typeof(ModdingScreenToggleInvalidatePatch),
                typeof(HotkeyInputPatch),
            };

            int ok = 0;
            int failed = 0;
            foreach (Type patchType in patchTypes)
            {
                try
                {
                    harmony.CreateClassProcessor(patchType).Patch();
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    ModDepLog.Error($"Patch install failed for {patchType.Name}: {ex}");
                }
            }

            try
            {
                ModManager.OnModDetected += OnRuntimeModDetected;
            }
            catch (Exception ex)
            {
                ModDepLog.Warn($"Subscribing ModManager.OnModDetected failed (ignored): {ex.Message}");
            }

            ModDepLog.Info($"{ModId} v{ModVersion} initialized (patches ok={ok}, failed={failed}; zero external mod dependencies).");
        }
        catch (Exception ex)
        {
            ModDepLog.Error($"{ModId} initializer error: {ex}");
        }
    }

    private static void OnRuntimeModDetected(Mod _)
    {
        ModSnapshotCollector.InvalidateCache();
    }
}
