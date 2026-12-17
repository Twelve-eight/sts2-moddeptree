using Godot;
using ModDepTree.Core;

namespace ModDepTree.UI;

/// <summary>
/// Native StS2 dark slate + warm gold border + parchment text visual theme,
/// aligned with QuriousSettingsStyle and StS2 UI palettes.
/// </summary>
internal static class ModDepTreeStyle
{
    public static readonly Color Backdrop = new(0.03f, 0.035f, 0.045f, 0.78f);
    public static readonly Color Background = new(0.085f, 0.09f, 0.10f, 0.98f);
    public static readonly Color PanelInner = new(0.105f, 0.112f, 0.124f, 0.98f);
    public static readonly Color Surface = new(0.135f, 0.145f, 0.158f);
    public static readonly Color SurfaceHover = new(0.195f, 0.20f, 0.195f);
    public static readonly Color SurfacePressed = new(0.24f, 0.215f, 0.16f);
    public static readonly Color RowNormal = new(0.12f, 0.128f, 0.14f, 0.92f);
    public static readonly Color RowSelected = new(0.23f, 0.205f, 0.145f, 0.98f);
    public static readonly Color Text = new(0.92f, 0.90f, 0.84f);
    public static readonly Color Muted = new(0.67f, 0.68f, 0.66f);
    public static readonly Color Gold = new(0.78f, 0.65f, 0.39f);
    public static readonly Color GoldSubtle = new(0.55f, 0.46f, 0.28f, 0.85f);

    public static readonly Color StatusLoaded = new(0.41f, 0.83f, 0.57f);
    public static readonly Color StatusDisabled = new(0.60f, 0.63f, 0.65f);
    public static readonly Color StatusError = new(1.00f, 0.44f, 0.42f);
    public static readonly Color StatusWarning = new(0.96f, 0.68f, 0.33f);
    public static readonly Color BadgeGameplay = new(0.90f, 0.76f, 0.43f);
    public static readonly Color BadgeUtility = new(0.43f, 0.76f, 0.89f);

    public const string HexLoaded = "#68d391";
    public const string HexDisabled = "#9aa0a6";
    public const string HexError = "#ff6b6b";
    public const string HexWarning = "#f6ad55";
    public const string HexGameplay = "#e6c36e";
    public const string HexUtility = "#6ec1e4";
    public const string HexMuted = "#a8aba7";
    public const string HexText = "#ebe6d6";

    public static StyleBoxFlat MakeBox(
        Color bg,
        Color? border = null,
        int borderWidth = 0,
        int radius = 6,
        int padH = 12,
        int padV = 8)
    {
        var box = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border ?? Gold,
            ContentMarginLeft = padH,
            ContentMarginRight = padH,
            ContentMarginTop = padV,
            ContentMarginBottom = padV,
        };
        box.SetCornerRadiusAll(radius);
        box.SetBorderWidthAll(borderWidth);
        return box;
    }

    public static StyleBoxFlat MakeRowBox(Color bg, Color leftAccent, bool selected)
    {
        var box = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = selected ? Gold : leftAccent,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 5,
            ContentMarginBottom = 5,
        };
        box.SetCornerRadiusAll(4);
        box.BorderWidthLeft = selected ? 4 : 3;
        box.BorderWidthTop = selected ? 1 : 0;
        box.BorderWidthRight = selected ? 1 : 0;
        box.BorderWidthBottom = selected ? 1 : 0;
        return box;
    }

    public static Theme CreateOverlayTheme()
    {
        var theme = new Theme { DefaultFontSize = 16 };

        foreach (string type in new[] { "Label", "Button", "LineEdit", "RichTextLabel" })
        {
            theme.SetColor("font_color", type, Text);
            theme.SetColor("font_hover_color", type, Text);
            theme.SetColor("font_pressed_color", type, Gold);
            theme.SetColor("font_focus_color", type, Gold);
            theme.SetColor("default_color", type, Text);
        }

        foreach (string type in new[] { "Button", "LineEdit" })
        {
            theme.SetStylebox("normal", type, MakeBox(Surface, GoldSubtle, borderWidth: 1, radius: 5, padH: 10, padV: 6));
            theme.SetStylebox("hover", type, MakeBox(SurfaceHover, Gold, borderWidth: 1, radius: 5, padH: 10, padV: 6));
            theme.SetStylebox("pressed", type, MakeBox(SurfacePressed, Gold, borderWidth: 2, radius: 5, padH: 10, padV: 6));
            theme.SetStylebox("focus", type, MakeBox(Surface, Gold, borderWidth: 2, radius: 5, padH: 10, padV: 6));
        }

        theme.SetColor("font_placeholder_color", "LineEdit", Muted);
        theme.SetColor("caret_color", "LineEdit", Gold);

        return theme;
    }

    public static Button CreateAccentButton(string text)
    {
        var btn = new Button
        {
            Text = text,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        btn.AddThemeFontSizeOverride("font_size", 16);
        btn.AddThemeColorOverride("font_color", Text);
        btn.AddThemeColorOverride("font_hover_color", new Color(1f, 0.96f, 0.85f));
        btn.AddThemeColorOverride("font_pressed_color", Gold);
        btn.AddThemeStyleboxOverride("normal", MakeBox(new Color(0.15f, 0.14f, 0.12f, 0.96f), Gold, borderWidth: 2, radius: 6, padH: 14, padV: 8));
        btn.AddThemeStyleboxOverride("hover", MakeBox(new Color(0.22f, 0.20f, 0.15f, 0.98f), new Color(0.92f, 0.78f, 0.48f), borderWidth: 2, radius: 6, padH: 14, padV: 8));
        btn.AddThemeStyleboxOverride("pressed", MakeBox(new Color(0.26f, 0.22f, 0.14f, 1.0f), Gold, borderWidth: 2, radius: 6, padH: 14, padV: 8));
        btn.AddThemeStyleboxOverride("focus", MakeBox(new Color(0.18f, 0.17f, 0.13f, 0.98f), Gold, borderWidth: 2, radius: 6, padH: 14, padV: 8));
        return btn;
    }

    public static void StyleTabButton(Button btn, bool active)
    {
        btn.AddThemeFontSizeOverride("font_size", 15);
        if (active)
        {
            btn.AddThemeColorOverride("font_color", new Color(1f, 0.95f, 0.82f));
            btn.AddThemeStyleboxOverride("normal", MakeBox(SurfacePressed, Gold, borderWidth: 2, radius: 5, padH: 12, padV: 6));
            btn.AddThemeStyleboxOverride("hover", MakeBox(SurfacePressed, Gold, borderWidth: 2, radius: 5, padH: 12, padV: 6));
        }
        else
        {
            btn.AddThemeColorOverride("font_color", Text);
            btn.AddThemeStyleboxOverride("normal", MakeBox(Surface, GoldSubtle, borderWidth: 1, radius: 5, padH: 12, padV: 6));
            btn.AddThemeStyleboxOverride("hover", MakeBox(SurfaceHover, Gold, borderWidth: 1, radius: 5, padH: 12, padV: 6));
        }
    }

    public static Color GetStatusAccentColor(ModLoadStatus? status, bool hasSevereIssue, bool hasWarningIssue)
    {
        if (hasSevereIssue || status == ModLoadStatus.Failed) return StatusError;
        if (hasWarningIssue) return StatusWarning;
        return status switch
        {
            ModLoadStatus.Loaded => StatusLoaded,
            ModLoadStatus.Disabled or ModLoadStatus.DisabledDuplicate => StatusDisabled,
            ModLoadStatus.AddedAtRuntime or ModLoadStatus.DiscoveredOnDiskOnly => StatusWarning,
            _ => StatusDisabled,
        };
    }

    public static string GetStatusHex(ModLoadStatus status) => status switch
    {
        ModLoadStatus.Loaded => HexLoaded,
        ModLoadStatus.Failed => HexError,
        ModLoadStatus.Disabled or ModLoadStatus.DisabledDuplicate => HexDisabled,
        ModLoadStatus.AddedAtRuntime or ModLoadStatus.DiscoveredOnDiskOnly => HexWarning,
        _ => HexMuted,
    };

    public static string GetStatusDisplay(ModLoadStatus status, bool zhs) => status switch
    {
        ModLoadStatus.Loaded => zhs ? "已加载" : "Loaded",
        ModLoadStatus.Failed => zhs ? "加载失败" : "Failed",
        ModLoadStatus.Disabled => zhs ? "未启用" : "Disabled",
        ModLoadStatus.DisabledDuplicate => zhs ? "重复禁用" : "Duplicate",
        ModLoadStatus.AddedAtRuntime => zhs ? "运行时新增" : "RuntimeAdded",
        ModLoadStatus.DiscoveredOnDiskOnly => zhs ? "仅磁盘发现" : "DiskOnly",
        _ => zhs ? "未知" : "None",
    };

    public static string GetEdgeIssueHex(EdgeIssueKind issue) => issue switch
    {
        EdgeIssueKind.Ok => HexLoaded,
        EdgeIssueKind.MissingTarget or EdgeIssueKind.TargetFailed or EdgeIssueKind.CircularDependency or EdgeIssueKind.IdCaseMismatch => HexError,
        EdgeIssueKind.TargetDisabled or EdgeIssueKind.TargetNotLoaded => HexDisabled,
        EdgeIssueKind.VersionTooLow or EdgeIssueKind.VersionUnparseable or EdgeIssueKind.ImplicitUndeclared or EdgeIssueKind.ImplicitMissingTarget => HexWarning,
        _ => HexMuted,
    };

    public static string GetEdgeIssueLabel(EdgeIssueKind issue, bool zhs) => issue switch
    {
        EdgeIssueKind.Ok => zhs ? "正常" : "OK",
        EdgeIssueKind.MissingTarget => zhs ? "缺失依赖" : "Missing",
        EdgeIssueKind.TargetDisabled => zhs ? "目标未启用" : "Target Disabled",
        EdgeIssueKind.TargetFailed => zhs ? "目标加载失败" : "Target Failed",
        EdgeIssueKind.TargetNotLoaded => zhs ? "目标未加载" : "Not Loaded",
        EdgeIssueKind.VersionTooLow => zhs ? "版本过低" : "Version Low",
        EdgeIssueKind.VersionUnparseable => zhs ? "版本格式异常" : "Version Invalid",
        EdgeIssueKind.CircularDependency => zhs ? "循环依赖" : "Cycle",
        EdgeIssueKind.ImplicitUndeclared => zhs ? "隐式DLL依赖(未声明)" : "Implicit DLL Ref",
        EdgeIssueKind.ImplicitMissingTarget => zhs ? "隐式DLL依赖(未找到目标)" : "Implicit DLL Missing",
        EdgeIssueKind.IdCaseMismatch => zhs ? "ID 大小写不匹配" : "ID Case Mismatch",
        _ => issue.ToString(),
    };
}
