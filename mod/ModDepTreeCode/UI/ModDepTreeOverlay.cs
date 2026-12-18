using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using ModDepTree.Core;
using ModDepTree.Runtime;

namespace ModDepTree.UI;

/// <summary>
/// Full-screen centered native-styled Mod Dependency Tree overlay mounted as an independent
/// CanvasLayer (Layer = 100) under NGame.Instance.
/// </summary>
internal partial class ModDepTreeOverlay : CanvasLayer
{
    private const string OverlayNodeName = "ModDepTreeOverlay";

    private static ModDepTreeOverlay? _instance;
    private static Key _swallowReleaseKey = Key.None;
    private static long _swallowReleaseUntilTickMs;

    private ModGraphReport? _report;
    private ModFilterTab _activeTab = ModFilterTab.All;
    private string _searchQuery = string.Empty;
    private bool _isMindMapMode = true;
    private MindMapDirection _mindMapDirection = MindMapDirection.ProviderToConsumer;
    private bool _includeStandaloneInMap = true;
    private bool _detailsVisible = true;
    private readonly HashSet<string> _expandedRowIds = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedNodeKey;
    private DependencyEdge? _selectedMissingEdge;
    private string? _selectedMissingSourceNodeKey;

    private Control? _backdropRoot;
    private bool _isBlockingScreenRegistered;
    private Label? _titleLabel;
    private RichTextLabel? _statsLabel;
    private Button? _viewMapBtn;
    private Button? _viewListBtn;
    private Button? _toggleDetailsBtn;
    private Button? _refreshButton;
    private Button? _closeButton;
    private Button? _tabAllBtn;
    private Button? _tabGameplayBtn;
    private Button? _tabAbnormalBtn;
    private Button? _tabConflictBtn;
    private HBoxContainer? _mapToolsBox;
    private HBoxContainer? _listToolsBox;
    private Button? _directionBtn;
    private Button? _standaloneToggleBtn;
    private Button? _zoomOutBtn;
    private Button? _fitViewBtn;
    private Button? _zoomInBtn;
    private Button? _expandAllBtn;
    private Button? _collapseAllBtn;
    private LineEdit? _searchInput;
    private Button? _clearSearchBtn;
    private ModDepMindMapCanvas? _mindMapCanvas;
    private ScrollContainer? _listScroll;
    private VBoxContainer? _treeListBox;
    private PanelContainer? _rightPanel;
    private Label? _detailTitleLabel;
    private Button? _copyCurrentBtn;
    private Button? _copyAllBtn;
    private RichTextLabel? _detailRichText;
    private HFlowContainer? _quickJumpBox;
    private Label? _footerHintLabel;
    private bool _built;

    public static bool IsOpen =>
        _instance != null
        && GodotObject.IsInstanceValid(_instance)
        && _instance.Visible
        && (_instance._backdropRoot == null || _instance._backdropRoot.Visible);

    public static void ShowPanel(bool forceRefresh = true)
    {
        ModDepTreeOverlay? overlay = GetOrCreate();
        if (overlay == null)
        {
            return;
        }

        overlay.SetOverlayVisible(true);
        overlay.RefreshData(forceRefresh);
    }

    public static void HidePanel()
    {
        if (_instance != null && GodotObject.IsInstanceValid(_instance))
        {
            _instance.SetOverlayVisible(false);
        }
    }

    public static void TogglePanel()
    {
        if (IsOpen)
        {
            HidePanel();
        }
        else
        {
            ShowPanel(forceRefresh: true);
        }
    }

    public static bool TryConsumeSwallowedKeyRelease(InputEventKey keyEv)
    {
        if (keyEv.Pressed || _swallowReleaseKey == Key.None)
        {
            return false;
        }

        long now = System.Environment.TickCount64;
        if (now > _swallowReleaseUntilTickMs)
        {
            _swallowReleaseKey = Key.None;
            return false;
        }

        if (keyEv.Keycode == _swallowReleaseKey)
        {
            _swallowReleaseKey = Key.None;
            return true;
        }

        return false;
    }

    public static bool TryHandleOpenHotkey(InputEventKey keyEv, Viewport? viewport)
    {
        if (_instance == null || !GodotObject.IsInstanceValid(_instance) || !IsOpen)
        {
            return false;
        }

        return _instance.HandleOpenHotkeyInternal(keyEv, viewport ?? _instance.GetViewport());
    }

    private static void ArmSwallowKeyRelease(Key key)
    {
        _swallowReleaseKey = key;
        _swallowReleaseUntilTickMs = System.Environment.TickCount64 + 1000;
    }

    private static ModDepTreeOverlay? GetOrCreate()
    {
        if (_instance != null && GodotObject.IsInstanceValid(_instance))
        {
            return _instance;
        }

        NGame? game = NGame.Instance;
        if (game == null || !GodotObject.IsInstanceValid(game))
        {
            ModDepLog.Warn("Cannot create ModDepTreeOverlay: NGame.Instance is not ready.");
            return null;
        }

        if (game.GetNodeOrNull<ModDepTreeOverlay>(OverlayNodeName) is { } existing &&
            GodotObject.IsInstanceValid(existing))
        {
            _instance = existing;
            existing.EnsureBuilt();
            return existing;
        }

        var overlay = new ModDepTreeOverlay
        {
            Name = OverlayNodeName,
            Layer = 100,
            ProcessMode = ProcessModeEnum.Always,
            Visible = false,
        };
        overlay.EnsureBuilt();
        game.AddChild(overlay);
        _instance = overlay;
        return overlay;
    }

    private void SetOverlayVisible(bool visible)
    {
        if (visible)
        {
            if (_backdropRoot != null && GodotObject.IsInstanceValid(_backdropRoot))
            {
                _backdropRoot.Visible = true;
            }
            Visible = true;
            RegisterBlockingScreen();
        }
        else
        {
            ReleaseFocusIfInsideOverlay();
            UnregisterBlockingScreen();
            if (_backdropRoot != null && GodotObject.IsInstanceValid(_backdropRoot))
            {
                _backdropRoot.Visible = false;
            }
            Visible = false;
        }
    }

    private void RegisterBlockingScreen()
    {
        if (_isBlockingScreenRegistered || _backdropRoot == null || !GodotObject.IsInstanceValid(_backdropRoot))
        {
            return;
        }

        try
        {
            NHotkeyManager.Instance?.AddBlockingScreen(_backdropRoot);
            _isBlockingScreenRegistered = true;
        }
        catch (Exception ex)
        {
            ModDepLog.Warn($"AddBlockingScreen failed (ignored): {ex.Message}");
        }
    }

    private void UnregisterBlockingScreen()
    {
        if (!_isBlockingScreenRegistered)
        {
            return;
        }
        _isBlockingScreenRegistered = false;

        try
        {
            if (_backdropRoot != null && GodotObject.IsInstanceValid(_backdropRoot))
            {
                NHotkeyManager.Instance?.RemoveBlockingScreen(_backdropRoot);
            }
        }
        catch (Exception ex)
        {
            ModDepLog.Warn($"RemoveBlockingScreen failed (ignored): {ex.Message}");
        }
    }

    private void ReleaseFocusIfInsideOverlay()
    {
        try
        {
            if (_searchInput != null && GodotObject.IsInstanceValid(_searchInput) && _searchInput.IsEditing())
            {
                _searchInput.Unedit();
            }

            Control? focusOwner = GetViewport()?.GuiGetFocusOwner();
            if (focusOwner != null && GodotObject.IsInstanceValid(focusOwner) && IsNodeOrDescendantOf(focusOwner, _backdropRoot))
            {
                if (focusOwner is LineEdit le && le.IsEditing())
                {
                    le.Unedit();
                }
                focusOwner.ReleaseFocus();
            }
            else if (_searchInput != null && GodotObject.IsInstanceValid(_searchInput) && _searchInput.HasFocus())
            {
                _searchInput.ReleaseFocus();
            }
        }
        catch (Exception ex)
        {
            ModDepLog.Warn($"ReleaseFocusIfInsideOverlay error (ignored): {ex.Message}");
        }
    }

    private static bool IsNodeOrDescendantOf(Node? candidate, Node? ancestor)
    {
        if (candidate == null || ancestor == null)
        {
            return false;
        }
        Node? curr = candidate;
        while (curr != null && GodotObject.IsInstanceValid(curr))
        {
            if (ReferenceEquals(curr, ancestor))
            {
                return true;
            }
            curr = curr.GetParent();
        }
        return false;
    }

    private bool HandleOpenHotkeyInternal(InputEventKey keyEv, Viewport? viewport)
    {
        if (!keyEv.Pressed || keyEv.Echo)
        {
            return false;
        }

        if (keyEv.Keycode == Key.Escape)
        {
            // If search box is actively being edited, first Esc exits edit mode & releases focus;
            // next Esc dismisses the overlay.
            if (_searchInput != null && GodotObject.IsInstanceValid(_searchInput) && _searchInput.HasFocus() && _searchInput.IsEditing())
            {
                _searchInput.Unedit();
                _searchInput.ReleaseFocus();
                ArmSwallowKeyRelease(Key.Escape);
                viewport?.SetInputAsHandled();
                return true;
            }

            ArmSwallowKeyRelease(Key.Escape);
            SetOverlayVisible(false);
            viewport?.SetInputAsHandled();
            return true;
        }

        if (keyEv.Keycode == Key.F7)
        {
            ArmSwallowKeyRelease(Key.F7);
            SetOverlayVisible(false);
            viewport?.SetInputAsHandled();
            return true;
        }

        return false;
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey keyEv)
        {
            if (!keyEv.Pressed)
            {
                if (TryConsumeSwallowedKeyRelease(keyEv))
                {
                    GetViewport()?.SetInputAsHandled();
                }
                return;
            }

            if (Visible && HandleOpenHotkeyInternal(keyEv, GetViewport()))
            {
                return;
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Visible)
        {
            GetViewport()?.SetInputAsHandled();
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (Visible)
        {
            GetViewport()?.SetInputAsHandled();
        }
    }

    public override void _ExitTree()
    {
        ReleaseFocusIfInsideOverlay();
        UnregisterBlockingScreen();
        if (ReferenceEquals(_instance, this))
        {
            _instance = null;
        }
    }

    private void EnsureBuilt()
    {
        if (_built)
        {
            return;
        }
        _built = true;

        _backdropRoot = new Control
        {
            Name = "BackdropRoot",
            MouseFilter = Control.MouseFilterEnum.Stop,
            Theme = ModDepTreeStyle.CreateOverlayTheme(),
            Visible = false,
        };
        _backdropRoot.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_backdropRoot);

        var dimRect = new ColorRect
        {
            Color = ModDepTreeStyle.Backdrop,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        dimRect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _backdropRoot.AddChild(dimRect);

        var outerMargin = new MarginContainer
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        outerMargin.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        outerMargin.AddThemeConstantOverride("margin_left", 64);
        outerMargin.AddThemeConstantOverride("margin_right", 64);
        outerMargin.AddThemeConstantOverride("margin_top", 40);
        outerMargin.AddThemeConstantOverride("margin_bottom", 40);
        _backdropRoot.AddChild(outerMargin);

        var windowPanel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        windowPanel.AddThemeStyleboxOverride("panel", ModDepTreeStyle.MakeBox(ModDepTreeStyle.Background, ModDepTreeStyle.Gold, borderWidth: 2, radius: 10, padH: 18, padV: 14));
        outerMargin.AddChild(windowPanel);

        var mainVBox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        mainVBox.AddThemeConstantOverride("separation", 10);
        windowPanel.AddChild(mainVBox);

        // --- Header Row 1: Title + Stats + Refresh + Close ---
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 12);
        mainVBox.AddChild(headerRow);

        _titleLabel = new Label
        {
            Text = "Mod 依赖树",
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 24);
        _titleLabel.AddThemeColorOverride("font_color", ModDepTreeStyle.Gold);
        headerRow.AddChild(_titleLabel);

        _statsLabel = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            ScrollActive = false,
            AutowrapMode = TextServer.AutowrapMode.Off,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _statsLabel.AddThemeFontSizeOverride("normal_font_size", 15);
        headerRow.AddChild(_statsLabel);

        _viewMapBtn = new Button
        {
            Text = "导图树",
            CustomMinimumSize = new Vector2(84, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _viewMapBtn.Pressed += () => SetViewMode(mindMap: true);
        headerRow.AddChild(_viewMapBtn);

        _viewListBtn = new Button
        {
            Text = "列表",
            CustomMinimumSize = new Vector2(68, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _viewListBtn.Pressed += () => SetViewMode(mindMap: false);
        headerRow.AddChild(_viewListBtn);

        _toggleDetailsBtn = new Button
        {
            Text = "收起详情",
            CustomMinimumSize = new Vector2(90, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _toggleDetailsBtn.Pressed += () =>
        {
            _detailsVisible = !_detailsVisible;
            ApplyPanelVisibility();
        };
        headerRow.AddChild(_toggleDetailsBtn);

        _refreshButton = new Button
        {
            Text = "刷新",
            CustomMinimumSize = new Vector2(76, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _refreshButton.Pressed += () => RefreshData(forceRefresh: true);
        headerRow.AddChild(_refreshButton);

        _closeButton = new Button
        {
            Text = "× 关闭",
            CustomMinimumSize = new Vector2(84, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _closeButton.Pressed += () => SetOverlayVisible(false);
        headerRow.AddChild(_closeButton);

        // --- Header Row 2: Filter Tabs + Mode Tools + Search ---
        var toolbarRow = new HBoxContainer();
        toolbarRow.AddThemeConstantOverride("separation", 8);
        mainVBox.AddChild(toolbarRow);

        _tabAllBtn = MakeTabButton(ModFilterTab.All);
        _tabGameplayBtn = MakeTabButton(ModFilterTab.AffectsGameplay);
        _tabAbnormalBtn = MakeTabButton(ModFilterTab.DisabledOrAbnormal);
        _tabConflictBtn = MakeTabButton(ModFilterTab.MissingOrConflict);

        toolbarRow.AddChild(_tabAllBtn);
        toolbarRow.AddChild(_tabGameplayBtn);
        toolbarRow.AddChild(_tabAbnormalBtn);
        toolbarRow.AddChild(_tabConflictBtn);

        toolbarRow.AddChild(new VSeparator { CustomMinimumSize = new Vector2(6, 28) });

        // Mind-map mode toolbar controls
        _mapToolsBox = new HBoxContainer();
        _mapToolsBox.AddThemeConstantOverride("separation", 6);
        toolbarRow.AddChild(_mapToolsBox);

        _directionBtn = new Button
        {
            CustomMinimumSize = new Vector2(126, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _directionBtn.Pressed += () =>
        {
            _mindMapDirection = _mindMapDirection == MindMapDirection.ProviderToConsumer
                ? MindMapDirection.ConsumerToProvider
                : MindMapDirection.ProviderToConsumer;
            UpdateLocalizedChrome(ModDepLog.IsChinese());
            RebuildActiveView(autoFitMap: true);
        };
        _mapToolsBox.AddChild(_directionBtn);

        _standaloneToggleBtn = new Button
        {
            CustomMinimumSize = new Vector2(104, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _standaloneToggleBtn.Pressed += () =>
        {
            _includeStandaloneInMap = !_includeStandaloneInMap;
            UpdateLocalizedChrome(ModDepLog.IsChinese());
            RebuildActiveView(autoFitMap: true);
        };
        _mapToolsBox.AddChild(_standaloneToggleBtn);

        _zoomOutBtn = new Button
        {
            Text = "−",
            CustomMinimumSize = new Vector2(34, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _zoomOutBtn.Pressed += () => _mindMapCanvas?.ZoomBy(1f / 1.18f);
        _mapToolsBox.AddChild(_zoomOutBtn);

        _fitViewBtn = new Button
        {
            CustomMinimumSize = new Vector2(72, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _fitViewBtn.Pressed += () => _mindMapCanvas?.FitToView(connectedPreferred: true);
        _mapToolsBox.AddChild(_fitViewBtn);

        _zoomInBtn = new Button
        {
            Text = "+",
            CustomMinimumSize = new Vector2(34, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _zoomInBtn.Pressed += () => _mindMapCanvas?.ZoomBy(1.18f);
        _mapToolsBox.AddChild(_zoomInBtn);

        // List mode toolbar controls
        _listToolsBox = new HBoxContainer { Visible = false };
        _listToolsBox.AddThemeConstantOverride("separation", 6);
        toolbarRow.AddChild(_listToolsBox);

        _expandAllBtn = new Button
        {
            Text = "全部展开",
            CustomMinimumSize = new Vector2(90, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _expandAllBtn.Pressed += ExpandAllRoots;
        _listToolsBox.AddChild(_expandAllBtn);

        _collapseAllBtn = new Button
        {
            Text = "全部折叠",
            CustomMinimumSize = new Vector2(90, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _collapseAllBtn.Pressed += () =>
        {
            _expandedRowIds.Clear();
            RebuildTreeList();
        };
        _listToolsBox.AddChild(_collapseAllBtn);

        _searchInput = new LineEdit
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(180, 34),
            ClearButtonEnabled = true,
        };
        _searchInput.TextChanged += text =>
        {
            _searchQuery = text ?? string.Empty;
            RebuildActiveView(autoFitMap: true);
        };
        toolbarRow.AddChild(_searchInput);

        _clearSearchBtn = new Button
        {
            Text = "清空",
            CustomMinimumSize = new Vector2(58, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _clearSearchBtn.Pressed += () =>
        {
            _searchQuery = string.Empty;
            if (_searchInput != null) _searchInput.Text = string.Empty;
            RebuildActiveView(autoFitMap: true);
        };
        toolbarRow.AddChild(_clearSearchBtn);

        // --- Body Split: Left Mind-Map/List (~68%) | Right Details (~32%) ---
        var split = new HSplitContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        mainVBox.AddChild(split);

        // Left Panel (hosts interactive Mind-Map Canvas OR expandable Tree List)
        var leftPanel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 2.15f,
        };
        leftPanel.AddThemeStyleboxOverride("panel", ModDepTreeStyle.MakeBox(ModDepTreeStyle.PanelInner, ModDepTreeStyle.GoldSubtle, borderWidth: 1, radius: 6, padH: 6, padV: 6));
        split.AddChild(leftPanel);

        _mindMapCanvas = new ModDepMindMapCanvas();
        _mindMapCanvas.NodeSelected += OnMindMapNodeSelected;
        leftPanel.AddChild(_mindMapCanvas);

        _listScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            Visible = false,
        };
        leftPanel.AddChild(_listScroll);

        _treeListBox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _treeListBox.AddThemeConstantOverride("separation", 4);
        _listScroll.AddChild(_treeListBox);

        // Right Panel (Collapsible Details & Diagnostics)
        _rightPanel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.0f,
        };
        _rightPanel.AddThemeStyleboxOverride("panel", ModDepTreeStyle.MakeBox(ModDepTreeStyle.PanelInner, ModDepTreeStyle.GoldSubtle, borderWidth: 1, radius: 6, padH: 12, padV: 10));
        split.AddChild(_rightPanel);

        var rightVBox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        rightVBox.AddThemeConstantOverride("separation", 8);
        _rightPanel.AddChild(rightVBox);

        var detailHeader = new HBoxContainer();
        detailHeader.AddThemeConstantOverride("separation", 8);
        rightVBox.AddChild(detailHeader);

        _detailTitleLabel = new Label
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipText = true,
        };
        _detailTitleLabel.AddThemeFontSizeOverride("font_size", 19);
        _detailTitleLabel.AddThemeColorOverride("font_color", ModDepTreeStyle.Gold);
        detailHeader.AddChild(_detailTitleLabel);

        _copyCurrentBtn = new Button
        {
            CustomMinimumSize = new Vector2(124, 32),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _copyCurrentBtn.Pressed += CopyCurrentDiagnostic;
        detailHeader.AddChild(_copyCurrentBtn);

        _copyAllBtn = new Button
        {
            CustomMinimumSize = new Vector2(124, 32),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        _copyAllBtn.Pressed += CopyFullReport;
        detailHeader.AddChild(_copyAllBtn);

        _detailRichText = new RichTextLabel
        {
            BbcodeEnabled = true,
            SelectionEnabled = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        _detailRichText.AddThemeFontSizeOverride("normal_font_size", 15);
        _detailRichText.AddThemeFontSizeOverride("bold_font_size", 15);
        rightVBox.AddChild(_detailRichText);

        _quickJumpBox = new HFlowContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _quickJumpBox.AddThemeConstantOverride("h_separation", 6);
        _quickJumpBox.AddThemeConstantOverride("v_separation", 6);
        rightVBox.AddChild(_quickJumpBox);

        // --- Footer Hint ---
        _footerHintLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _footerHintLabel.AddThemeFontSizeOverride("font_size", 13);
        _footerHintLabel.AddThemeColorOverride("font_color", ModDepTreeStyle.Muted);
        mainVBox.AddChild(_footerHintLabel);
    }

    private static void ClearChildren(Node parent)
    {
        for (int i = parent.GetChildCount() - 1; i >= 0; i--)
        {
            Node child = parent.GetChild(i);
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private Button MakeTabButton(ModFilterTab tab)
    {
        var btn = new Button
        {
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            CustomMinimumSize = new Vector2(110, 34),
        };
        btn.Pressed += () =>
        {
            _activeTab = tab;
            UpdateTabStyles();
            RebuildActiveView(autoFitMap: true);
        };
        return btn;
    }

    private void SetViewMode(bool mindMap)
    {
        if (_isMindMapMode == mindMap) return;
        _isMindMapMode = mindMap;
        ApplyPanelVisibility();
        RebuildActiveView(autoFitMap: mindMap);
    }

    private void ApplyPanelVisibility()
    {
        if (_mindMapCanvas != null) _mindMapCanvas.Visible = _isMindMapMode;
        if (_listScroll != null) _listScroll.Visible = !_isMindMapMode;
        if (_mapToolsBox != null) _mapToolsBox.Visible = _isMindMapMode;
        if (_listToolsBox != null) _listToolsBox.Visible = !_isMindMapMode;
        if (_rightPanel != null) _rightPanel.Visible = _detailsVisible;
        if (_viewMapBtn != null) ModDepTreeStyle.StyleTabButton(_viewMapBtn, _isMindMapMode);
        if (_viewListBtn != null) ModDepTreeStyle.StyleTabButton(_viewListBtn, !_isMindMapMode);
        UpdateLocalizedChrome(ModDepLog.IsChinese());
    }

    private void OnMindMapNodeSelected(MindMapNodeItem item)
    {
        if (item.IsMissingPlaceholder)
        {
            _selectedNodeKey = null;
            _selectedMissingEdge = item.MissingSampleEdge;
            _selectedMissingSourceNodeKey = item.MissingSampleEdge?.SourceNodeKey;
        }
        else
        {
            _selectedMissingEdge = null;
            _selectedMissingSourceNodeKey = null;
            _selectedNodeKey = item.NodeKey;
        }

        RebuildDetailsPanel();
    }

    private void RebuildActiveView(bool autoFitMap)
    {
        if (_isMindMapMode)
        {
            RebuildMindMap(autoFitMap);
        }
        else
        {
            RebuildTreeList();
        }
    }

    private void RebuildMindMap(bool autoFit)
    {
        if (_mindMapCanvas == null || _report == null) return;
        bool zhs = ModDepLog.IsChinese();
        MindMapLayoutResult layout = MindMapLayoutEngine.BuildLayout(
            _report,
            _activeTab,
            _searchQuery,
            _mindMapDirection,
            _includeStandaloneInMap,
            zhs);

        _mindMapCanvas.SetLayout(layout, zhs, autoFit);

        string? visualKey = _selectedMissingEdge != null
            ? MindMapLayoutEngine.BuildMissingKey(_selectedMissingEdge.TargetId)
            : _selectedNodeKey;
        if (!string.IsNullOrEmpty(visualKey) && layout.NodesByKey.ContainsKey(visualKey))
        {
            _mindMapCanvas.SetSelectedVisualKey(visualKey, centerOnNode: false);
        }
        else if (!autoFit)
        {
            _mindMapCanvas.ClearSpotlight();
        }
    }

    private void RefreshData(bool forceRefresh)
    {
        _selectedMissingEdge = null;
        _selectedMissingSourceNodeKey = null;

        _report = ModSnapshotCollector.GetReport(forceRefresh);
        bool zhs = ModDepLog.IsChinese();
        ApplyPanelVisibility();
        UpdateLocalizedChrome(zhs);
        UpdateStatsHeader(zhs);
        UpdateTabStyles();

        if (_selectedNodeKey != null && !_report.NodesByKey.ContainsKey(_selectedNodeKey))
        {
            _selectedNodeKey = null;
        }
        if (_selectedNodeKey == null && _report.Nodes.Count > 0)
        {
            // Prefer selecting the biggest dependency root (e.g. BaseLib) so the user immediately sees
            // a rich parent-child dependency tree on first open instead of an isolated leaf.
            ModNodeAnalysis? topHub = _report.Nodes
                .OrderByDescending(n => n.ReverseDependents.Count)
                .ThenByDescending(n => n.OutgoingEdges.Count)
                .FirstOrDefault();
            _selectedNodeKey = (topHub != null && (topHub.ReverseDependents.Count > 0 || topHub.OutgoingEdges.Count > 0))
                ? topHub.NodeKey
                : _report.Nodes[0].NodeKey;
        }

        RebuildActiveView(autoFitMap: true);
        // On initial open in Mind-Map mode, show the whole tree at full brightness (no dimming)
        // while still populating the right details panel for the selected root!
        if (_isMindMapMode && forceRefresh)
        {
            _mindMapCanvas?.ClearSpotlight();
        }
        RebuildDetailsPanel();
    }

    private void ResetCopyButtonLabels(bool zhs)
    {
        if (_copyCurrentBtn != null) _copyCurrentBtn.Text = zhs ? "复制当前诊断" : "Copy Diagnostic";
        if (_copyAllBtn != null) _copyAllBtn.Text = zhs ? "复制完整报告" : "Copy All Report";
    }

    private void UpdateLocalizedChrome(bool zhs)
    {
        if (_titleLabel != null) _titleLabel.Text = zhs ? "Mod 依赖树" : "Mod Dependency Tree";
        if (_viewMapBtn != null) _viewMapBtn.Text = zhs ? "导图树" : "Mind Map";
        if (_viewListBtn != null) _viewListBtn.Text = zhs ? "列表" : "List";
        if (_toggleDetailsBtn != null)
        {
            _toggleDetailsBtn.Text = _detailsVisible
                ? (zhs ? "收起详情" : "Hide Info")
                : (zhs ? "展开详情" : "Show Info");
        }
        if (_refreshButton != null) _refreshButton.Text = zhs ? "刷新" : "Refresh";
        if (_closeButton != null) _closeButton.Text = zhs ? "× 关闭" : "× Close";
        if (_directionBtn != null)
        {
            _directionBtn.Text = _mindMapDirection == MindMapDirection.ProviderToConsumer
                ? (zhs ? "基座 → 上层" : "Lib → Mods")
                : (zhs ? "Mod → 前置" : "Mod → Deps");
        }
        if (_standaloneToggleBtn != null)
        {
            _standaloneToggleBtn.Text = _includeStandaloneInMap
                ? (zhs ? "含独立项 ✓" : "Standalone ✓")
                : (zhs ? "仅依赖树" : "Trees Only");
        }
        if (_fitViewBtn != null) _fitViewBtn.Text = zhs ? "适配全树" : "Fit Tree";
        if (_expandAllBtn != null) _expandAllBtn.Text = zhs ? "全部展开" : "Expand All";
        if (_collapseAllBtn != null) _collapseAllBtn.Text = zhs ? "全部折叠" : "Collapse All";
        if (_clearSearchBtn != null) _clearSearchBtn.Text = zhs ? "清空" : "Clear";
        ResetCopyButtonLabels(zhs);

        if (_searchInput != null)
        {
            _searchInput.PlaceholderText = zhs
                ? "搜索 Mod 名称 / ID / 作者 / 依赖 / DLL 引用..."
                : "Search name / ID / author / dependency / DLL ref...";
        }

        if (_footerHintLabel != null)
        {
            string ts = _report?.GeneratedAtUtc.ToLocalTime().ToString("HH:mm:ss") ?? "--:--:--";
            _footerHintLabel.Text = _isMindMapMode
                ? (zhs
                    ? $"[拖拽空白] 平移画布  |  [滚轮] 缩放  |  [单击卡片] 高亮整条上下游链  |  [双击] 居中  |  [F7/Esc] 关闭  |  扫描于 {ts}"
                    : $"[Drag] Pan  |  [Wheel] Zoom  |  [Click Card] Spotlight Full Chain  |  [Double-Click] Center  |  [F7/Esc] Close  |  Scanned {ts}")
                : (zhs
                    ? $"[F7] 开关面板  |  [Esc] 关闭  |  已于 {ts} 扫描（来源：ModManager + 本地 Manifest + 静态 PE AssemblyRefs，不加载未启用 DLL）"
                    : $"[F7] Toggle  |  [Esc] Close  |  Scanned at {ts} (ModManager + local manifests + static PE AssemblyRefs; disabled DLLs are never loaded)");
        }
    }

    private void UpdateStatsHeader(bool zhs)
    {
        if (_report == null || _statsLabel == null) return;
        ModGraphSummary s = _report.Summary;
        int inactive = s.DisabledCount + s.DisabledDuplicateCount + s.AddedAtRuntimeCount + s.DiskOnlyCount + s.NoneStateCount;
        int alerts = s.FailedCount + s.EngineErrorModCount + s.MissingDependencyEdgeCount + s.VersionMismatchEdgeCount + s.CaseMismatchEdgeCount + s.CycleNodeCount;

        _statsLabel.Text = zhs
            ? $"[color={ModDepTreeStyle.HexLoaded}]已加载 {s.LoadedCount}[/color]  ·  " +
              $"[color={ModDepTreeStyle.HexGameplay}]影响游戏(G1) {s.LoadedGameplayCount}[/color]  ·  " +
              $"[color={ModDepTreeStyle.HexUtility}]纯辅助(G0) {s.LoadedNonGameplayCount}[/color]  ·  " +
              $"[color={ModDepTreeStyle.HexDisabled}]未启用/其他 {inactive}[/color]  ·  " +
              $"[color={(alerts > 0 ? ModDepTreeStyle.HexError : ModDepTreeStyle.HexMuted)}]失败/报错/缺依赖/循环 {alerts}[/color]" +
              (s.ImplicitPeEdgeCount > 0 ? $"  ·  [color={ModDepTreeStyle.HexWarning}]隐式DLL {s.ImplicitPeEdgeCount}[/color]" : string.Empty)
            : $"[color={ModDepTreeStyle.HexLoaded}]Loaded {s.LoadedCount}[/color]  ·  " +
              $"[color={ModDepTreeStyle.HexGameplay}]Gameplay(G1) {s.LoadedGameplayCount}[/color]  ·  " +
              $"[color={ModDepTreeStyle.HexUtility}]Utility(G0) {s.LoadedNonGameplayCount}[/color]  ·  " +
              $"[color={ModDepTreeStyle.HexDisabled}]Inactive {inactive}[/color]  ·  " +
              $"[color={(alerts > 0 ? ModDepTreeStyle.HexError : ModDepTreeStyle.HexMuted)}]Alerts {alerts}[/color]" +
              (s.ImplicitPeEdgeCount > 0 ? $"  ·  [color={ModDepTreeStyle.HexWarning}]Implicit DLL {s.ImplicitPeEdgeCount}[/color]" : string.Empty);

        int countAll = _report.Nodes.Count;
        int countG1 = _report.Nodes.Count(n => n.Record.AffectsGameplay);
        int countAbnormal = _report.Nodes.Count(n => n.IsAbnormal);
        int countConflict = _report.Nodes.Count(n => n.HasMissingOrConflict);

        if (_tabAllBtn != null) _tabAllBtn.Text = zhs ? $"全部 ({countAll})" : $"All ({countAll})";
        if (_tabGameplayBtn != null) _tabGameplayBtn.Text = zhs ? $"影响游戏 ({countG1})" : $"Gameplay ({countG1})";
        if (_tabAbnormalBtn != null) _tabAbnormalBtn.Text = zhs ? $"未启用与异常 ({countAbnormal})" : $"Inactive & Issues ({countAbnormal})";
        if (_tabConflictBtn != null) _tabConflictBtn.Text = zhs ? $"缺失与冲突 ({countConflict})" : $"Missing & Conflicts ({countConflict})";
    }

    private void UpdateTabStyles()
    {
        if (_tabAllBtn != null) ModDepTreeStyle.StyleTabButton(_tabAllBtn, _activeTab == ModFilterTab.All);
        if (_tabGameplayBtn != null) ModDepTreeStyle.StyleTabButton(_tabGameplayBtn, _activeTab == ModFilterTab.AffectsGameplay);
        if (_tabAbnormalBtn != null) ModDepTreeStyle.StyleTabButton(_tabAbnormalBtn, _activeTab == ModFilterTab.DisabledOrAbnormal);
        if (_tabConflictBtn != null) ModDepTreeStyle.StyleTabButton(_tabConflictBtn, _activeTab == ModFilterTab.MissingOrConflict);
    }

    private void ExpandAllRoots()
    {
        if (_report == null) return;
        foreach (ModNodeAnalysis node in _report.Nodes)
        {
            if (node.OutgoingEdges.Count > 0)
            {
                _expandedRowIds.Add(node.NodeKey);
            }
        }
        RebuildTreeList();
    }

    private void RebuildTreeList()
    {
        if (_treeListBox == null || _report == null)
        {
            return;
        }

        ClearChildren(_treeListBox);

        bool zhs = ModDepLog.IsChinese();
        List<TreeRowView> rows = DepGraphAnalyzer.BuildTreeRows(_report, _activeTab, _searchQuery, _expandedRowIds);

        if (rows.Count == 0)
        {
            var empty = new Label
            {
                Text = zhs ? "当前筛选条件下没有匹配的 Mod。" : "No mods match the current filter.",
                HorizontalAlignment = HorizontalAlignment.Center,
                CustomMinimumSize = new Vector2(0, 80),
                VerticalAlignment = VerticalAlignment.Center,
            };
            empty.AddThemeColorOverride("font_color", ModDepTreeStyle.Muted);
            _treeListBox.AddChild(empty);
            return;
        }

        foreach (TreeRowView row in rows)
        {
            _treeListBox.AddChild(CreateTreeRowControl(row, zhs));
        }
    }

    private Control CreateTreeRowControl(TreeRowView row, bool zhs)
    {
        var hbox = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        hbox.AddThemeConstantOverride("separation", 4);

        if (!string.IsNullOrEmpty(row.TreePrefix))
        {
            var prefixLabel = new Label
            {
                Text = row.TreePrefix,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            prefixLabel.AddThemeFontSizeOverride("font_size", 15);
            prefixLabel.AddThemeColorOverride("font_color", ModDepTreeStyle.GoldSubtle);
            hbox.AddChild(prefixLabel);
        }

        if (row.HasChildren)
        {
            var toggleBtn = new Button
            {
                Text = row.IsExpanded ? "▾" : "▸",
                CustomMinimumSize = new Vector2(28, 30),
                MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            };
            string captureRowId = row.RowId;
            toggleBtn.Pressed += () =>
            {
                if (!_expandedRowIds.Add(captureRowId))
                {
                    _expandedRowIds.Remove(captureRowId);
                }
                RebuildTreeList();
            };
            hbox.AddChild(toggleBtn);
        }
        else
        {
            hbox.AddChild(new Control { CustomMinimumSize = new Vector2(28, 30), MouseFilter = Control.MouseFilterEnum.Ignore });
        }

        bool isSelected = row.IsMissingPlaceholder
            ? ReferenceEquals(_selectedMissingEdge, row.IncomingEdge)
            : (!string.IsNullOrEmpty(row.NodeKey) && string.Equals(_selectedNodeKey, row.NodeKey, StringComparison.OrdinalIgnoreCase));

        bool isOptionalMissing = row.IsMissingPlaceholder && (row.IncomingEdge?.IsOptional ?? false);

        bool hasSevere = (row.IsMissingPlaceholder && !isOptionalMissing)
            || row.IsCycleMarker
            || (row.IncomingEdge?.IsBlockingIssue ?? false)
            || (row.Analysis?.HasMissingOrBrokenDep ?? false)
            || (row.Analysis?.HasCycle ?? false)
            || (row.Analysis?.HasEngineErrors ?? false);
        bool hasWarn = isOptionalMissing
            || (row.IncomingEdge?.IsWarningIssue ?? false)
            || (row.Analysis?.HasImplicitPeWarning ?? false)
            || (row.Analysis?.HasTransitiveWarning ?? false)
            || (row.Analysis?.Record.HasPendingSettingsRestartChange ?? false);

        Color accent = ModDepTreeStyle.GetStatusAccentColor(row.Status, hasSevere, hasWarn);

        Color textColor = row.IsMissingPlaceholder
            ? (isOptionalMissing ? ModDepTreeStyle.Muted : ModDepTreeStyle.StatusError)
            : ModDepTreeStyle.Text;

        var rowBtn = new Button
        {
            Text = BuildRowButtonText(row, zhs),
            Alignment = HorizontalAlignment.Left,
            ClipText = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 32),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        rowBtn.AddThemeFontSizeOverride("font_size", 15);
        rowBtn.AddThemeColorOverride("font_color", textColor);
        rowBtn.AddThemeStyleboxOverride("normal", ModDepTreeStyle.MakeRowBox(isSelected ? ModDepTreeStyle.RowSelected : ModDepTreeStyle.RowNormal, accent, isSelected));
        rowBtn.AddThemeStyleboxOverride("hover", ModDepTreeStyle.MakeRowBox(isSelected ? ModDepTreeStyle.RowSelected : ModDepTreeStyle.SurfaceHover, accent, isSelected));
        rowBtn.AddThemeStyleboxOverride("pressed", ModDepTreeStyle.MakeRowBox(ModDepTreeStyle.RowSelected, ModDepTreeStyle.Gold, true));

        rowBtn.Pressed += () =>
        {
            if (row.IsMissingPlaceholder)
            {
                _selectedNodeKey = null;
                _selectedMissingEdge = row.IncomingEdge;
                _selectedMissingSourceNodeKey = row.IncomingEdge?.SourceNodeKey;
            }
            else
            {
                _selectedMissingEdge = null;
                _selectedMissingSourceNodeKey = null;
                _selectedNodeKey = row.NodeKey;
            }
            RebuildTreeList();
            RebuildDetailsPanel();
        };

        hbox.AddChild(rowBtn);
        return hbox;
    }

    private static string BuildRowButtonText(TreeRowView row, bool zhs)
    {
        var sb = new StringBuilder();

        if (row.IsMissingPlaceholder)
        {
            DependencyEdge? e = row.IncomingEdge;
            bool isOpt = e?.IsOptional ?? false;
            string badge = e?.Origin == DependencyOrigin.PeAssemblyRef
                ? (zhs ? "[缺失DLL目标]" : "[Missing DLL]")
                : (isOpt
                    ? (zhs ? "[可选-未安装]" : "[Optional-Absent]")
                    : (zhs ? "[缺失]" : "[Missing]"));
            string minVer = !string.IsNullOrWhiteSpace(e?.MinVersion) ? $" >= {e!.MinVersion}" : string.Empty;
            string dllTag = !string.IsNullOrWhiteSpace(e?.SourceDllFile) ? $" (PE:{e!.SourceDllFile})" : string.Empty;
            string prefixGlyph = isOpt ? "○" : "✕";
            sb.Append($"{prefixGlyph} {badge} {row.DisplayId}{minVer}{dllTag}");
            return sb.ToString();
        }

        if (row.IsCycleMarker)
        {
            sb.Append(zhs ? $"↻ [循环] {row.DisplayName} ({row.DisplayId})" : $"↻ [Cycle] {row.DisplayName} ({row.DisplayId})");
            return sb.ToString();
        }

        ModLoadStatus status = row.Status ?? ModLoadStatus.None;
        string glyph = status switch
        {
            ModLoadStatus.Loaded => "●",
            ModLoadStatus.Failed => "▲",
            ModLoadStatus.Disabled or ModLoadStatus.DisabledDuplicate => "○",
            _ => "◈",
        };
        string statusTag = ModDepTreeStyle.GetStatusDisplay(status, zhs);
        string gpTag = row.AffectsGameplay == true ? "G1" : "G0";
        string verTag = MindMapLayoutEngine.FormatVersionTag(row.Version);
        string ver = string.IsNullOrEmpty(verTag) ? string.Empty : $" {verTag}";

        sb.Append($"{glyph} [{statusTag}] [{gpTag}] {row.DisplayName}{ver}");

        if (row.Depth == 0 && row.Analysis != null)
        {
            ModNodeAnalysis a = row.Analysis;
            if (a.OutgoingEdges.Count > 0)
            {
                sb.Append($"  ({a.OutgoingEdges.Count})");
            }
            if (a.HasCycle) sb.Append(zhs ? " [循环]" : " [Cycle]");
            if (a.HasMissingOrBrokenDep) sb.Append(zhs ? " [缺/断依赖]" : " [BrokenDep]");
            if (a.HasVersionIssue) sb.Append(zhs ? " [版本异常]" : " [Ver]");
            if (a.HasImplicitPeWarning) sb.Append(zhs ? " [隐式DLL]" : " [ImplicitDLL]");
            if (a.HasTransitiveWarning) sb.Append(zhs ? " [传递风险]" : " [Transitive]");
            if (a.Record.HasPendingSettingsRestartChange) sb.Append(zhs ? " [需重启]" : " [Restart]");
        }
        else if (row.IncomingEdge != null)
        {
            DependencyEdge e = row.IncomingEdge;
            if (!string.IsNullOrWhiteSpace(e.MinVersion))
            {
                sb.Append($" (req>={e.MinVersion})");
            }
            if (e.IsOptional) sb.Append(zhs ? " [可选]" : " [Opt]");
            if (e.Origin == DependencyOrigin.PeAssemblyRef) sb.Append(zhs ? " [隐式DLL]" : " [ImplicitDLL]");
            if (e.Issue != EdgeIssueKind.Ok)
            {
                sb.Append($" [{ModDepTreeStyle.GetEdgeIssueLabel(e.Issue, zhs)}]");
            }
        }

        return sb.ToString();
    }

    private void RebuildDetailsPanel()
    {
        if (_detailRichText == null || _detailTitleLabel == null || _quickJumpBox == null)
        {
            return;
        }

        ClearChildren(_quickJumpBox);

        bool zhs = ModDepLog.IsChinese();
        ResetCopyButtonLabels(zhs);

        if (_report == null)
        {
            _detailTitleLabel.Text = zhs ? "无数据" : "No Data";
            _detailRichText.Text = string.Empty;
            return;
        }

        if (_selectedMissingEdge != null)
        {
            RenderMissingEdgeDetails(_selectedMissingEdge, zhs);
            return;
        }

        if (_selectedNodeKey == null || !_report.NodesByKey.TryGetValue(_selectedNodeKey, out ModNodeAnalysis? node))
        {
            _detailTitleLabel.Text = zhs ? "请选择左侧 Mod 查看详情" : "Select a mod on the left";
            _detailRichText.Text = zhs
                ? $"[color={ModDepTreeStyle.HexMuted}]点击左侧任意 Mod 节点查看依赖、静态 PE AssemblyRefs 与反向依赖详情。[/color]"
                : $"[color={ModDepTreeStyle.HexMuted}]Select any mod on the left to inspect manifest dependencies, static PE AssemblyRefs, and reverse dependents.[/color]";
            return;
        }

        RenderModNodeDetails(node, zhs);
    }

    private void RenderMissingEdgeDetails(DependencyEdge edge, bool zhs)
    {
        if (_detailTitleLabel == null || _detailRichText == null || _quickJumpBox == null || _report == null)
        {
            return;
        }

        string titlePrefix = edge.IsOptional
            ? (zhs ? "可选目标(未安装): " : "Optional Target (Not Installed): ")
            : (zhs ? "缺失目标: " : "Missing Target: ");
        _detailTitleLabel.Text = titlePrefix + edge.TargetId;

        string headColor = edge.IsOptional ? ModDepTreeStyle.HexMuted : ModDepTreeStyle.HexError;
        string headText = edge.IsOptional
            ? (zhs ? "可选依赖 Mod 未安装（不影响必需加载）" : "Optional dependency mod is not installed")
            : (zhs ? "未找到匹配的已安装 Mod" : "No matching installed mod found");

        var sb = new StringBuilder();
        sb.AppendLine($"[color={headColor}][b]{headText}[/b][/color]");
        sb.AppendLine($"{(zhs ? "目标 ID / 程序集" : "Target ID / Assembly")}: [b]{Esc(edge.TargetId)}[/b]");
        if (!string.IsNullOrWhiteSpace(edge.MinVersion))
        {
            sb.AppendLine($"{(zhs ? "要求最低版本" : "Required Min Version")}: >= {Esc(edge.MinVersion)}");
        }
        if (!string.IsNullOrWhiteSpace(edge.SourceDllFile))
        {
            sb.AppendLine($"{(zhs ? "来源 DLL" : "Source DLL")}: {Esc(edge.SourceDllFile)} (v{Esc(edge.PeRefVersion)})");
        }
        if (!string.IsNullOrWhiteSpace(edge.IssueDetail))
        {
            sb.AppendLine($"[color={ModDepTreeStyle.HexWarning}]{Esc(edge.IssueDetail)}[/color]");
        }

        sb.AppendLine();
        sb.AppendLine($"[color={ModDepTreeStyle.HexGameplay}][b]{(zhs ? "引用此目标的 Mod" : "Mods referencing this target")}[/b][/color]");
        int jumps = 0;
        foreach (ModNodeAnalysis n in _report.Nodes)
        {
            if (n.OutgoingEdges.Any(e => string.Equals(e.TargetId, edge.TargetId, StringComparison.OrdinalIgnoreCase)))
            {
                string stHex = ModDepTreeStyle.GetStatusHex(n.Record.LoadStatus);
                sb.AppendLine($"  • {Esc(n.Record.DisplayName)} ({Esc(n.Record.Id)}) [color={stHex}]({ModDepTreeStyle.GetStatusDisplay(n.Record.LoadStatus, zhs)})[/color]");
                if (jumps < 8)
                {
                    AddQuickJumpButton($"{(zhs ? "跳至" : "Go")}: {n.Record.DisplayName}", n.NodeKey);
                    jumps++;
                }
            }
        }

        _detailRichText.Text = sb.ToString();
    }

    private void RenderModNodeDetails(ModNodeAnalysis node, bool zhs)
    {
        if (_detailTitleLabel == null || _detailRichText == null || _quickJumpBox == null)
        {
            return;
        }

        ModRecord r = node.Record;
        _detailTitleLabel.Text = $"{r.DisplayName} ({r.Id})";

        var sb = new StringBuilder();
        string stHex = ModDepTreeStyle.GetStatusHex(r.LoadStatus);
        string gpHex = r.AffectsGameplay ? ModDepTreeStyle.HexGameplay : ModDepTreeStyle.HexUtility;
        string gpText = r.AffectsGameplay
            ? (zhs ? "影响游戏内容 (gameplay=1)" : "Affects Gameplay (gameplay=1)")
            : (zhs ? "纯辅助 / 不改玩法 (gameplay=0)" : "Non-Gameplay / Utility (gameplay=0)");

        sb.AppendLine($"[color={stHex}][b]{ModDepTreeStyle.GetStatusDisplay(r.LoadStatus, zhs)}[/b][/color]  |  [color={gpHex}][b]{gpText}[/b][/color]");
        sb.AppendLine($"ID: [b]{Esc(r.Id)}[/b]   |   {(zhs ? "版本" : "Version")}: [b]{Esc(r.Version ?? (zhs ? "(未声明)" : "(none)"))}[/b]");
        sb.AppendLine($"{(zhs ? "作者" : "Author")}: {Esc(r.Author ?? (zhs ? "(未知)" : "(unknown)"))}   |   {(zhs ? "最低游戏版本" : "Min Game Ver")}: {Esc(r.MinGameVersion ?? "-")}");

        string srcText = r.Source switch
        {
            ModSourceKind.ModsDirectory => zhs ? "本地 mods/ 目录" : "Local mods/ directory",
            ModSourceKind.SteamWorkshop => zhs ? "Steam 创意工坊" : "Steam Workshop",
            ModSourceKind.DiskFallback => zhs ? "磁盘兜底扫描" : "Disk fallback scan",
            _ => r.Source.ToString(),
        };
        if (r.WorkshopId.HasValue)
        {
            srcText += $" (Workshop ID: {r.WorkshopId.Value})";
        }
        sb.AppendLine($"{(zhs ? "来源" : "Source")}: {Esc(srcText)}");

        if (r.IsDisabledInSettings.HasValue)
        {
            string setState = r.IsDisabledInSettings.Value ? (zhs ? "设置中已禁用" : "Disabled in settings") : (zhs ? "设置中已启用" : "Enabled in settings");
            string pending = r.HasPendingSettingsRestartChange
                ? $" [color={ModDepTreeStyle.HexWarning}]({(zhs ? "需重启生效" : "Restart Required")})[/color]"
                : string.Empty;
            sb.AppendLine($"{(zhs ? "配置状态" : "Settings")}: {setState}{pending}");
        }

        sb.AppendLine($"{(zhs ? "目录路径" : "Directory")}: [color={ModDepTreeStyle.HexMuted}]{Esc(string.IsNullOrEmpty(r.DirectoryPath) ? "(n/a)" : r.DirectoryPath)}[/color]");
        sb.AppendLine($"{(zhs ? "载荷声明" : "Payloads")}: DLL={(r.HasDll ? "Yes" : "No")}, PCK={(r.HasPck ? "Yes" : "No")}" +
                      (r.ExtraDlls.Count > 0 ? $", extra_dlls=({Esc(string.Join(", ", r.ExtraDlls))})" : string.Empty));

        if (!string.IsNullOrWhiteSpace(r.Description))
        {
            string desc = r.Description!.Length > 360 ? r.Description[..360] + "..." : r.Description;
            sb.AppendLine($"[color={ModDepTreeStyle.HexMuted}]{Esc(desc)}[/color]");
        }

        // Direct & Implicit Dependencies
        sb.AppendLine();
        sb.AppendLine($"[color={ModDepTreeStyle.HexGameplay}][b]{(zhs ? $"依赖项 ({node.OutgoingEdges.Count})" : $"Dependencies ({node.OutgoingEdges.Count})")}[/b][/color]");
        if (node.OutgoingEdges.Count == 0)
        {
            sb.AppendLine($"  [color={ModDepTreeStyle.HexMuted}]{(zhs ? "(无声明依赖与外部 DLL 引用)" : "(no declared or implicit dependencies)")}[/color]");
        }
        else
        {
            foreach (DependencyEdge e in node.OutgoingEdges)
            {
                string issueHex = e.IsOptional && e.Issue == EdgeIssueKind.MissingTarget
                    ? ModDepTreeStyle.HexMuted
                    : ModDepTreeStyle.GetEdgeIssueHex(e.Issue);
                string req = string.IsNullOrWhiteSpace(e.MinVersion) ? string.Empty : $" >= {Esc(e.MinVersion)}";
                string actual = string.IsNullOrWhiteSpace(e.TargetVersion) ? string.Empty : $" ({(zhs ? "当前" : "installed")} {Esc(e.TargetVersion)})";
                string originTag = e.Origin switch
                {
                    DependencyOrigin.PeAssemblyRef => zhs ? "(仅DLL隐式)" : "(PE-Implicit)",
                    DependencyOrigin.OptionalManifest => zhs ? "(可选)" : "(Optional)",
                    DependencyOrigin.ManifestLegacyString => zhs ? "(旧格式字符串)" : "(LegacyStr)",
                    _ => e.VerifiedByPeRef ? "(Manifest+PE)" : "(Manifest)",
                };

                sb.AppendLine($"  • [b]{Esc(e.TargetDisplayName ?? e.TargetId)}[/b] ({Esc(e.TargetId)}){req}{actual} [color={ModDepTreeStyle.HexMuted}]{originTag}[/color] -> [color={issueHex}][b]{ModDepTreeStyle.GetEdgeIssueLabel(e.Issue, zhs)}[/b][/color]");
                if (!string.IsNullOrWhiteSpace(e.IssueDetail))
                {
                    sb.AppendLine($"      [color={issueHex}]{Esc(e.IssueDetail)}[/color]");
                }
            }
        }

        // Static PE AssemblyRefs
        sb.AppendLine();
        sb.AppendLine($"[color={ModDepTreeStyle.HexUtility}][b]{(zhs ? "静态 PE AssemblyRefs（不加载 DLL）" : "Static PE AssemblyRefs (No Load)")}[/b][/color]");
        sb.AppendLine($"  {(zhs ? "已扫描 DLL" : "Scanned DLLs")}: {(r.ScannedDllFiles.Count > 0 ? Esc(string.Join(", ", r.ScannedDllFiles)) : (zhs ? "(无)" : "(none)"))}");
        if (r.PeExternalReferences.Count == 0)
        {
            sb.AppendLine($"  [color={ModDepTreeStyle.HexMuted}]{(zhs ? "(无非系统/非引擎外部程序集引用)" : "(no non-system/engine external assembly references)")}[/color]");
        }
        else
        {
            foreach (PeAssemblyRefInfo pe in r.PeExternalReferences)
            {
                string tag = pe.IsBundledInModDir
                    ? $" [color={ModDepTreeStyle.HexUtility}]({(zhs ? "同目录自带DLL" : "Bundled-Local")})[/color]"
                    : string.Empty;
                sb.AppendLine($"  • {Esc(pe.AssemblyName)} v{Esc(pe.Version)} [color={ModDepTreeStyle.HexMuted}](from {Esc(pe.SourceDllFile)})[/color]{tag}");
            }
        }
        foreach (string warn in r.PeScanWarnings)
        {
            sb.AppendLine($"  [color={ModDepTreeStyle.HexWarning}]! {Esc(warn)}[/color]");
        }

        // Reverse Dependents
        sb.AppendLine();
        sb.AppendLine($"[color={ModDepTreeStyle.HexGameplay}][b]{(zhs ? $"反向依赖 / 被谁依赖 ({node.ReverseDependents.Count})" : $"Reverse Dependents ({node.ReverseDependents.Count})")}[/b][/color]");
        if (node.ReverseDependents.Count == 0)
        {
            sb.AppendLine($"  [color={ModDepTreeStyle.HexMuted}]{(zhs ? "(当前没有其他 Mod 依赖此 Mod)" : "(no other mods depend on this mod)")}[/color]");
        }
        else
        {
            foreach (ReverseDependentInfo rev in node.ReverseDependents)
            {
                string revHex = ModDepTreeStyle.GetStatusHex(rev.DependentStatus);
                string req = string.IsNullOrWhiteSpace(rev.RequiredMinVersion) ? string.Empty : $" (req >= {Esc(rev.RequiredMinVersion)})";
                string kindTag = rev.Origin == DependencyOrigin.PeAssemblyRef
                    ? (zhs ? " (隐式DLL)" : " (ImplicitDLL)")
                    : (rev.IsOptional ? (zhs ? " (可选)" : " (Optional)") : string.Empty);
                sb.AppendLine($"  • {Esc(rev.DependentDisplayName)} ({Esc(rev.DependentId)}) [color={revHex}]({ModDepTreeStyle.GetStatusDisplay(rev.DependentStatus, zhs)})[/color]{req}{kindTag}");
            }
        }

        // Errors, Cycles & Transitive Warnings
        if (node.CycleChains.Count > 0 || node.TransitiveWarnings.Count > 0 || r.EngineErrors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"[color={ModDepTreeStyle.HexError}][b]{(zhs ? "错误、循环与传递警告" : "Errors, Cycles & Transitive Warnings")}[/b][/color]");
            foreach (string c in node.CycleChains)
            {
                sb.AppendLine($"  [color={ModDepTreeStyle.HexError}]↻ {Esc(c)}[/color]");
            }
            foreach (string tw in node.TransitiveWarnings)
            {
                sb.AppendLine($"  [color={ModDepTreeStyle.HexWarning}]⚠ {(zhs ? "传递风险" : "Transitive")}: {Esc(tw)}[/color]");
            }
            foreach (string err in r.EngineErrors)
            {
                sb.AppendLine($"  [color={ModDepTreeStyle.HexError}]✕ {Esc(err)}[/color]");
            }
        }

        _detailRichText.Text = sb.ToString();

        // Quick jump buttons for direct targets & reverse dependents (up to 8)
        int jumpCount = 0;
        var seenJumps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { node.NodeKey };
        foreach (DependencyEdge e in node.OutgoingEdges)
        {
            if (jumpCount >= 8) break;
            if (!string.IsNullOrEmpty(e.TargetNodeKey) && seenJumps.Add(e.TargetNodeKey))
            {
                AddQuickJumpButton($"→ {e.TargetDisplayName ?? e.TargetId}", e.TargetNodeKey);
                jumpCount++;
            }
        }
        foreach (ReverseDependentInfo rev in node.ReverseDependents)
        {
            if (jumpCount >= 8) break;
            if (seenJumps.Add(rev.DependentNodeKey))
            {
                AddQuickJumpButton($"← {rev.DependentDisplayName}", rev.DependentNodeKey);
                jumpCount++;
            }
        }
    }

    private void AddQuickJumpButton(string text, string targetNodeKey)
    {
        if (_quickJumpBox == null) return;
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, 28),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        btn.AddThemeFontSizeOverride("font_size", 13);
        btn.Pressed += () =>
        {
            _selectedMissingEdge = null;
            _selectedMissingSourceNodeKey = null;
            _selectedNodeKey = targetNodeKey;
            if (_isMindMapMode)
            {
                _mindMapCanvas?.SetSelectedVisualKey(targetNodeKey, centerOnNode: true);
            }
            else
            {
                RebuildTreeList();
            }
            RebuildDetailsPanel();
        };
        _quickJumpBox.AddChild(btn);
    }

    private void CopyCurrentDiagnostic()
    {
        if (_report == null) return;
        bool zhs = ModDepLog.IsChinese();
        string text;
        if (_selectedNodeKey != null && _report.NodesByKey.TryGetValue(_selectedNodeKey, out ModNodeAnalysis? node))
        {
            text = DepGraphAnalyzer.FormatModDiagnosticText(node, zhs);
        }
        else if (_selectedMissingEdge != null)
        {
            text = $"Missing target: {_selectedMissingEdge.TargetId} ({_selectedMissingEdge.IssueDetail})";
        }
        else
        {
            text = DepGraphAnalyzer.FormatFullReportText(_report, zhs);
        }

        DisplayServer.ClipboardSet(text);
        if (_copyCurrentBtn != null)
        {
            _copyCurrentBtn.Text = zhs ? "已复制 ✓" : "Copied ✓";
        }
    }

    private void CopyFullReport()
    {
        if (_report == null) return;
        bool zhs = ModDepLog.IsChinese();
        string text = DepGraphAnalyzer.FormatFullReportText(_report, zhs);
        DisplayServer.ClipboardSet(text);
        if (_copyAllBtn != null)
        {
            _copyAllBtn.Text = zhs ? "已复制全部 ✓" : "Copied All ✓";
        }
    }

    private static string Esc(string? s) => MainMenuSummaryFormatter.EscapeBbcode(s);
}
