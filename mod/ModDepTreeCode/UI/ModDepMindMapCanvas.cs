using System;
using System.Collections.Generic;
using Godot;
using ModDepTree.Core;

namespace ModDepTree.UI;

/// <summary>
/// Interactive 2D vector mind-map canvas for ModDepTree.
/// Renders layered parent-child dependency trees as StS2-styled node cards connected by
/// antialiased Bezier curves with directional arrows and relationship pill badges.
/// Supports pan (drag), cursor-centered zoom (wheel), click-to-spotlight full upstream/downstream
/// dependency chains, double-click centering, and smart fit-to-view.
/// </summary>
internal partial class ModDepMindMapCanvas : Control
{
    private const float MinZoom = 0.28f;
    private const float MaxZoom = 1.85f;
    private const float DragThresholdPx = 6f;

    private MindMapLayoutResult? _layout;
    private MindMapHighlightSet _highlight = new();
    private string? _selectedKey;
    private string? _hoveredKey;
    private bool _isChinese = true;

    private Vector2 _panOffset = new(24f, 24f);
    private float _zoom = 1.0f;
    private bool _pendingAutoFit;

    private bool _pointerDown;
    private bool _isDragging;
    private Vector2 _pointerDownPos;
    private Vector2 _lastPointerPos;
    private string? _pointerDownNodeKey;

    private readonly StyleBoxFlat _pillBox = new()
    {
        BgColor = new Color(0.08f, 0.088f, 0.102f, 0.94f),
        BorderColor = ModDepTreeStyle.GoldSubtle,
        ContentMarginLeft = 6,
        ContentMarginRight = 6,
        ContentMarginTop = 2,
        ContentMarginBottom = 2,
    };

    private readonly StyleBoxFlat _glowBox = new()
    {
        BgColor = new Color(0.90f, 0.76f, 0.43f, 0.16f),
        BorderColor = new Color(0.95f, 0.80f, 0.46f, 0.85f),
    };

    private readonly StyleBoxFlat _cardBox = new();

    public event Action<MindMapNodeItem>? NodeSelected;
    public event Action<float>? ZoomChanged;

    public float CurrentZoom => _zoom;

    public ModDepMindMapCanvas()
    {
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.Click;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        _pillBox.SetCornerRadiusAll(9);
        _pillBox.SetBorderWidthAll(1);
        _glowBox.SetCornerRadiusAll(9);
        _glowBox.SetBorderWidthAll(2);
        _cardBox.SetCornerRadiusAll(7);
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized && _pendingAutoFit && Size.X > 80f && Size.Y > 80f)
        {
            _pendingAutoFit = false;
            FitToView(connectedPreferred: true);
        }
        else if (what == NotificationMouseExit)
        {
            if (_hoveredKey != null)
            {
                _hoveredKey = null;
                MouseDefaultCursorShape = CursorShape.Arrow;
                QueueRedraw();
            }
        }
    }

    public void SetLayout(MindMapLayoutResult layout, bool isChinese, bool autoFit)
    {
        _layout = layout;
        _isChinese = isChinese;

        if (_selectedKey != null && !layout.NodesByKey.ContainsKey(_selectedKey))
        {
            _selectedKey = null;
        }
        _highlight = MindMapLayoutEngine.ComputeHighlightChain(layout, _selectedKey);

        if (autoFit)
        {
            if (Size.X > 80f && Size.Y > 80f)
            {
                _pendingAutoFit = false;
                FitToView(connectedPreferred: true);
            }
            else
            {
                _pendingAutoFit = true;
            }
        }

        QueueRedraw();
    }

    public void SetSelectedVisualKey(string? visualKey, bool centerOnNode = false)
    {
        _selectedKey = visualKey;
        _highlight = _layout != null
            ? MindMapLayoutEngine.ComputeHighlightChain(_layout, _selectedKey)
            : new MindMapHighlightSet();

        if (centerOnNode && !string.IsNullOrEmpty(visualKey))
        {
            CenterOnKey(visualKey);
        }
        else
        {
            QueueRedraw();
        }
    }

    public void ClearSpotlight()
    {
        if (_highlight.IsActive)
        {
            _highlight = new MindMapHighlightSet();
            QueueRedraw();
        }
    }

    public void ZoomBy(float factor)
    {
        Vector2 pivot = Size * 0.5f;
        ApplyZoomAround(pivot, _zoom * factor);
    }

    public void ResetZoom100()
    {
        if (!string.IsNullOrEmpty(_selectedKey) && _layout != null && _layout.NodesByKey.ContainsKey(_selectedKey))
        {
            _zoom = 1.0f;
            ZoomChanged?.Invoke(_zoom);
            CenterOnKey(_selectedKey);
            return;
        }

        _zoom = 1.0f;
        _panOffset = new Vector2(20f, 16f);
        ZoomChanged?.Invoke(_zoom);
        QueueRedraw();
    }

    public void FitToView(bool connectedPreferred = true)
    {
        if (_layout == null || _layout.Nodes.Count == 0 || Size.X < 60f || Size.Y < 60f)
        {
            _zoom = 1.0f;
            _panOffset = new Vector2(20f, 20f);
            ZoomChanged?.Invoke(_zoom);
            QueueRedraw();
            return;
        }

        // Compute bounds of connected dependency trees first (if requested & present) so the
        // main mind-map tree fills the viewport cleanly at a readable zoom instead of shrinking
        // to accommodate 30 standalone mods below.
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;

        bool useConnectedOnly = connectedPreferred && _layout.ConnectedNodeCount > 0;
        int counted = 0;
        foreach (MindMapNodeItem n in _layout.Nodes)
        {
            if (useConnectedOnly && n.IsStandalone) continue;
            if (n.X < minX) minX = n.X;
            if (n.Y < minY) minY = n.Y;
            if (n.X + n.Width > maxX) maxX = n.X + n.Width;
            if (n.Y + n.Height > maxY) maxY = n.Y + n.Height;
            counted++;
        }

        if (counted == 0)
        {
            minX = 0f;
            minY = 0f;
            maxX = MathF.Max(MindMapLayoutEngine.CardWidth, _layout.TotalWidth);
            maxY = MathF.Max(MindMapLayoutEngine.CardHeight, _layout.TotalHeight);
        }
        else
        {
            minY = MathF.Max(0f, minY - MindMapLayoutEngine.SectionHeaderHeight - 10f);
        }

        float contentW = MathF.Max(120f, maxX - minX + 64f);
        float contentH = MathF.Max(120f, maxY - minY + 92f); // Leave room for bottom legend strip

        float availW = MathF.Max(100f, Size.X - 32f);
        float availH = MathF.Max(100f, Size.Y - 64f);

        float fitZoom = MathF.Min(availW / contentW, availH / contentH);
        // Never zoom in past 1.05x on auto-fit; if tree is tall, keep at least 0.58x readable on initial view
        // while aligning to the top-left of the primary tree so users immediately read card titles clearly.
        if (connectedPreferred && fitZoom < 0.62f)
        {
            _zoom = Math.Clamp(availW / contentW, 0.62f, 1.0f);
            float scaledW = (maxX - minX) * _zoom;
            float offsetX = scaledW < availW ? (Size.X - scaledW) * 0.5f - minX * _zoom : 24f - minX * _zoom;
            _panOffset = new Vector2(offsetX, 20f - minY * _zoom);
        }
        else
        {
            _zoom = Math.Clamp(fitZoom, MinZoom, 1.05f);
            float centerX = (minX + maxX) * 0.5f;
            float centerY = (minY + maxY) * 0.5f;
            _panOffset = new Vector2(
                Size.X * 0.5f - centerX * _zoom,
                (Size.Y - 36f) * 0.5f - centerY * _zoom);
        }

        ZoomChanged?.Invoke(_zoom);
        QueueRedraw();
    }

    public void CenterOnKey(string visualKey)
    {
        if (_layout == null || !_layout.NodesByKey.TryGetValue(visualKey, out MindMapNodeItem? node))
        {
            return;
        }

        if (_zoom < 0.78f)
        {
            _zoom = 0.92f;
            ZoomChanged?.Invoke(_zoom);
        }

        Vector2 worldCenter = new(node.X + node.Width * 0.5f, node.Y + node.Height * 0.5f);
        _panOffset = new Vector2(Size.X * 0.5f, (Size.Y - 32f) * 0.5f) - worldCenter * _zoom;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
            {
                ApplyZoomAround(mb.Position, _zoom * 1.12f);
                AcceptEvent();
                return;
            }
            if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
            {
                ApplyZoomAround(mb.Position, _zoom / 1.12f);
                AcceptEvent();
                return;
            }

            if (mb.ButtonIndex is MouseButton.Left or MouseButton.Middle)
            {
                if (mb.Pressed)
                {
                    GrabFocus();
                    _pointerDown = true;
                    _isDragging = mb.ButtonIndex == MouseButton.Middle;
                    _pointerDownPos = mb.Position;
                    _lastPointerPos = mb.Position;
                    _pointerDownNodeKey = mb.ButtonIndex == MouseButton.Left ? HitTestNode(mb.Position)?.Key : null;

                    if (mb.ButtonIndex == MouseButton.Left && mb.DoubleClick && _pointerDownNodeKey != null)
                    {
                        _pointerDown = false;
                        _isDragging = false;
                        SelectNodeByKey(_pointerDownNodeKey, center: true);
                        AcceptEvent();
                        return;
                    }

                    AcceptEvent();
                    return;
                }
                else if (_pointerDown)
                {
                    bool wasDrag = _isDragging;
                    string? downKey = _pointerDownNodeKey;
                    _pointerDown = false;
                    _isDragging = false;
                    _pointerDownNodeKey = null;

                    if (!wasDrag && mb.ButtonIndex == MouseButton.Left)
                    {
                        MindMapNodeItem? hit = HitTestNode(mb.Position);
                        if (hit != null && string.Equals(hit.Key, downKey, StringComparison.OrdinalIgnoreCase))
                        {
                            SelectNodeByKey(hit.Key, center: false);
                        }
                        else if (hit == null)
                        {
                            // Clicking empty space restores full brightness across the whole tree.
                            ClearSpotlight();
                        }
                    }

                    UpdateHoverCursor(mb.Position);
                    AcceptEvent();
                    return;
                }
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if (_pointerDown)
            {
                Vector2 delta = mm.Position - _lastPointerPos;
                _lastPointerPos = mm.Position;

                if (!_isDragging && (mm.Position - _pointerDownPos).Length() >= DragThresholdPx)
                {
                    _isDragging = true;
                    MouseDefaultCursorShape = CursorShape.Drag;
                }

                if (_isDragging)
                {
                    _panOffset += delta;
                    QueueRedraw();
                    AcceptEvent();
                    return;
                }
            }
            else
            {
                UpdateHoverCursor(mm.Position);
            }
        }
    }

    private void SelectNodeByKey(string key, bool center)
    {
        if (_layout == null || !_layout.NodesByKey.TryGetValue(key, out MindMapNodeItem? node))
        {
            return;
        }

        _selectedKey = key;
        _highlight = MindMapLayoutEngine.ComputeHighlightChain(_layout, key);
        if (center)
        {
            CenterOnKey(key);
        }
        else
        {
            QueueRedraw();
        }
        NodeSelected?.Invoke(node);
    }

    private void ApplyZoomAround(Vector2 screenPivot, float targetZoom)
    {
        float clamped = Math.Clamp(targetZoom, MinZoom, MaxZoom);
        if (MathF.Abs(clamped - _zoom) < 0.0005f) return;

        Vector2 worldBefore = ScreenToWorld(screenPivot);
        _zoom = clamped;
        _panOffset = screenPivot - worldBefore * _zoom;
        ZoomChanged?.Invoke(_zoom);
        QueueRedraw();
    }

    private void UpdateHoverCursor(Vector2 screenPos)
    {
        MindMapNodeItem? hit = HitTestNode(screenPos);
        string? nextHover = hit?.Key;
        if (!string.Equals(nextHover, _hoveredKey, StringComparison.OrdinalIgnoreCase))
        {
            _hoveredKey = nextHover;
            MouseDefaultCursorShape = _hoveredKey != null ? CursorShape.PointingHand : CursorShape.Arrow;
            QueueRedraw();
        }
    }

    private Vector2 ScreenToWorld(Vector2 screenPos) => (screenPos - _panOffset) / _zoom;

    private MindMapNodeItem? HitTestNode(Vector2 screenPos)
    {
        if (_layout == null || _layout.Nodes.Count == 0) return null;
        Vector2 w = ScreenToWorld(screenPos);
        for (int i = _layout.Nodes.Count - 1; i >= 0; i--)
        {
            MindMapNodeItem n = _layout.Nodes[i];
            if (w.X >= n.X && w.X <= n.X + n.Width && w.Y >= n.Y && w.Y <= n.Y + n.Height)
            {
                return n;
            }
        }
        return null;
    }

    public override void _Draw()
    {
        Font font = GetThemeDefaultFont() ?? ThemeDB.FallbackFont;
        Rect2 vpRect = new(Vector2.Zero, Size);

        // 1. Dark architectural dot-grid background in screen space.
        DrawRect(vpRect, new Color(0.072f, 0.078f, 0.090f, 1.0f));
        DrawDotGrid(vpRect);

        if (_layout == null || _layout.Nodes.Count == 0)
        {
            string emptyMsg = _isChinese
                ? "当前筛选条件下没有可显示的 Mod 节点。"
                : "No mod nodes match the current filter.";
            Vector2 sz = font.GetStringSize(emptyMsg, HorizontalAlignment.Center, -1, 16);
            DrawString(font, new Vector2((Size.X - sz.X) * 0.5f, Size.Y * 0.48f), emptyMsg, HorizontalAlignment.Left, -1, 16, ModDepTreeStyle.Muted);
            return;
        }

        // 2. Enter world transform (pan + zoom).
        DrawSetTransform(_panOffset, 0f, new Vector2(_zoom, _zoom));

        // 2a. Section headers (Tree #1, Tree #2, Standalone divider).
        DrawSections(font);

        // 2b. Edges: draw non-highlighted edges first, then spotlighted edges on top.
        bool hasSpotlight = _highlight.IsActive;
        for (int pass = 0; pass < 2; pass++)
        {
            bool drawHighlightedPass = pass == 1;
            if (!hasSpotlight && drawHighlightedPass) break;

            for (int i = 0; i < _layout.Edges.Count; i++)
            {
                bool isHl = !hasSpotlight || _highlight.HighlightedEdgeIndices.Contains(i);
                if (hasSpotlight && isHl != drawHighlightedPass) continue;

                DrawEdge(_layout.Edges[i], font, isHl, hasSpotlight);
            }
        }

        // 2c. Node cards: draw dimmed/background cards first, then highlighted/selected cards on top.
        for (int pass = 0; pass < 2; pass++)
        {
            bool drawFrontPass = pass == 1;
            foreach (MindMapNodeItem node in _layout.Nodes)
            {
                bool isFocus = string.Equals(node.Key, _selectedKey, StringComparison.OrdinalIgnoreCase);
                bool isHl = !hasSpotlight || _highlight.IsNodeHighlighted(node.Key);
                bool isFront = isFocus || (hasSpotlight && isHl);
                if (isFront != drawFrontPass) continue;

                DrawNodeCard(node, font, isFocus, isHl, hasSpotlight);
            }
        }

        // 3. Return to screen space for crisp HUD legend & zoom indicator.
        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
        DrawLegendHud(font);
    }

    private void DrawDotGrid(Rect2 vpRect)
    {
        float step = MathF.Max(18f, 32f * _zoom);
        float startX = ((_panOffset.X % step) + step) % step;
        float startY = ((_panOffset.Y % step) + step) % step;
        Color dotColor = new(0.28f, 0.30f, 0.34f, 0.28f);

        for (float x = startX; x < vpRect.Size.X; x += step)
        {
            for (float y = startY; y < vpRect.Size.Y; y += step)
            {
                DrawRect(new Rect2(x - 1f, y - 1f, 2f, 2f), dotColor);
            }
        }
    }

    private void DrawSections(Font font)
    {
        if (_layout == null) return;
        foreach (MindMapSectionHeader sec in _layout.Sections)
        {
            Color lineColor = sec.IsStandaloneSection
                ? new Color(0.55f, 0.58f, 0.62f, 0.45f)
                : new Color(0.78f, 0.65f, 0.39f, 0.45f);
            Color textColor = sec.IsStandaloneSection
                ? ModDepTreeStyle.Muted
                : ModDepTreeStyle.Gold;

            DrawString(font, new Vector2(sec.X, sec.Y + 18f), sec.Title, HorizontalAlignment.Left, -1, 14, textColor);
            float lineY = sec.Y + 24f;
            DrawLine(new Vector2(sec.X, lineY), new Vector2(sec.X + sec.Width, lineY), lineColor, 1.2f, true);
        }
    }

    private void DrawEdge(MindMapEdgeItem item, Font font, bool isHighlighted, bool hasSpotlight)
    {
        if (_layout == null) return;
        if (!_layout.NodesByKey.TryGetValue(item.FromKey, out MindMapNodeItem? from) ||
            !_layout.NodesByKey.TryGetValue(item.ToKey, out MindMapNodeItem? to))
        {
            return;
        }

        (Color baseColor, bool dashed) = GetEdgeVisualStyle(item.Edge, item.IsBackEdge);
        float alpha = (!hasSpotlight || isHighlighted) ? 0.94f : 0.16f;
        Color color = new(baseColor.R, baseColor.G, baseColor.B, alpha);
        float width = (hasSpotlight && isHighlighted) ? 2.6f : 1.9f;

        Vector2 p0, p1, p2, p3;
        bool isSelfLoop = string.Equals(from.Key, to.Key, StringComparison.OrdinalIgnoreCase);

        if (isSelfLoop)
        {
            p0 = new Vector2(from.X + from.Width * 0.72f, from.Y);
            p3 = new Vector2(from.X + from.Width * 0.28f, from.Y);
            p1 = p0 + new Vector2(36f, -54f);
            p2 = p3 + new Vector2(-36f, -54f);
        }
        else if (item.IsBackEdge || from.X + from.Width > to.X + 8f)
        {
            // Arched feedback curve above the cards for cycle edges.
            p0 = new Vector2(from.X + from.Width * 0.5f, from.Y);
            p3 = new Vector2(to.X + to.Width * 0.5f, to.Y);
            float arch = MathF.Min(130f, 54f + MathF.Abs(p3.X - p0.X) * 0.16f);
            float topY = MathF.Min(p0.Y, p3.Y) - arch;
            p1 = new Vector2(p0.X, topY);
            p2 = new Vector2(p3.X, topY);
        }
        else
        {
            // Classic smooth horizontal mind-map S-curve: parent right-center -> child left-center.
            p0 = new Vector2(from.X + from.Width, from.Y + from.Height * 0.5f);
            p3 = new Vector2(to.X, to.Y + to.Height * 0.5f);
            float dx = MathF.Max(48f, MathF.Abs(p3.X - p0.X) * 0.46f);
            p1 = new Vector2(p0.X + dx, p0.Y);
            p2 = new Vector2(p3.X - dx, p3.Y);
        }

        // Sample cubic Bezier.
        const int segments = 22;
        var pts = new Vector2[segments + 1];
        for (int s = 0; s <= segments; s++)
        {
            float t = s / (float)segments;
            pts[s] = EvalCubic(p0, p1, p2, p3, t);
        }

        // Draw subtle glow behind highlighted active-chain edges.
        if (hasSpotlight && isHighlighted)
        {
            DrawPolyline(pts, new Color(baseColor.R, baseColor.G, baseColor.B, 0.24f), width + 4.5f, true);
        }

        if (dashed)
        {
            for (int s = 0; s < segments; s += 2)
            {
                DrawLine(pts[s], pts[s + 1], color, width, true);
            }
        }
        else
        {
            DrawPolyline(pts, color, width, true);
        }

        // Draw crisp arrowhead at target entry point.
        Vector2 tip = pts[segments];
        Vector2 tangent = (tip - pts[segments - 1]).Normalized();
        if (tangent.LengthSquared() < 0.001f) tangent = Vector2.Right;
        Vector2 perp = new(-tangent.Y, tangent.X);
        float arrowLen = (hasSpotlight && isHighlighted) ? 10.5f : 9.0f;
        float arrowHalfW = (hasSpotlight && isHighlighted) ? 5.2f : 4.4f;
        Vector2[] tri =
        {
            tip,
            tip - tangent * arrowLen + perp * arrowHalfW,
            tip - tangent * arrowLen - perp * arrowHalfW,
        };
        DrawColoredPolygon(tri, color);

        // Draw origin socket dot on parent side.
        DrawCircle(p0, 3.2f, color);

        // Draw relationship pill label along the curve (avoid clutter when heavily zoomed out unless spotlighted).
        bool showLabel = isHighlighted && (_zoom >= 0.44f || hasSpotlight || item.Edge.Issue != EdgeIssueKind.Ok);
        if (showLabel)
        {
            string label = MindMapLayoutEngine.BuildEdgeLabel(item.Edge, _isChinese);
            Vector2 labelPos = EvalCubic(p0, p1, p2, p3, item.LabelT);
            int labelFontSize = 11;
            Vector2 textSz = font.GetStringSize(label, HorizontalAlignment.Left, -1, labelFontSize);
            float pillW = textSz.X + 12f;
            float pillH = 18f;
            Rect2 pillRect = new(labelPos.X - pillW * 0.5f, labelPos.Y - pillH * 0.5f, pillW, pillH);

            _pillBox.BgColor = new Color(0.08f, 0.088f, 0.102f, hasSpotlight && isHighlighted ? 0.97f : 0.90f);
            _pillBox.BorderColor = new Color(baseColor.R, baseColor.G, baseColor.B, hasSpotlight && isHighlighted ? 0.95f : 0.65f);
            DrawStyleBox(_pillBox, pillRect);

            Color textCol = new(
                MathF.Min(1f, baseColor.R * 0.55f + 0.45f),
                MathF.Min(1f, baseColor.G * 0.55f + 0.45f),
                MathF.Min(1f, baseColor.B * 0.55f + 0.45f),
                alpha);
            DrawString(
                font,
                new Vector2(pillRect.Position.X + 6f, pillRect.Position.Y + 13f),
                label,
                HorizontalAlignment.Left,
                -1,
                labelFontSize,
                textCol);
        }
    }

    private void DrawNodeCard(MindMapNodeItem node, Font font, bool isSelected, bool isHighlighted, bool hasSpotlight)
    {
        Rect2 rect = new(node.X, node.Y, node.Width, node.Height);
        bool isHovered = string.Equals(node.Key, _hoveredKey, StringComparison.OrdinalIgnoreCase);

        float alpha = (!hasSpotlight || isHighlighted) ? 1.0f : 0.25f;
        if (!node.IsMatched && !hasSpotlight)
        {
            alpha = 0.72f;
        }

        Color accent = node.IsMissingPlaceholder
            ? (node.IsOptionalOnlyMissing ? ModDepTreeStyle.StatusDisabled : ModDepTreeStyle.StatusError)
            : ModDepTreeStyle.GetStatusAccentColor(node.Status, node.HasSevereIssue, node.HasWarningIssue);

        // Soft drop shadow.
        DrawRect(new Rect2(rect.Position + new Vector2(3f, 4f), rect.Size), new Color(0f, 0f, 0f, 0.34f * alpha));

        // Selection outer glow.
        if (isSelected)
        {
            DrawStyleBox(_glowBox, rect.Grow(4f));
        }

        // Determine card fill & border.
        Color bg;
        if (node.IsMissingPlaceholder)
        {
            bg = node.IsOptionalOnlyMissing
                ? new Color(0.11f, 0.12f, 0.135f, 0.90f * alpha)
                : new Color(0.20f, 0.095f, 0.105f, 0.95f * alpha);
        }
        else if (isSelected)
        {
            bg = new Color(0.24f, 0.21f, 0.145f, 0.98f);
        }
        else if (isHovered)
        {
            bg = new Color(0.19f, 0.195f, 0.205f, 0.97f * alpha);
        }
        else if (hasSpotlight && _highlight.UpstreamKeys.Contains(node.Key))
        {
            bg = new Color(0.12f, 0.17f, 0.19f, 0.96f);
        }
        else if (hasSpotlight && _highlight.DownstreamKeys.Contains(node.Key))
        {
            bg = new Color(0.17f, 0.155f, 0.125f, 0.96f);
        }
        else
        {
            bg = new Color(0.125f, 0.134f, 0.148f, 0.96f * alpha);
        }

        Color borderColor = isSelected
            ? ModDepTreeStyle.Gold
            : (isHovered
                ? new Color(0.90f, 0.76f, 0.43f, 0.92f)
                : (hasSpotlight && isHighlighted
                    ? new Color(accent.R, accent.G, accent.B, 0.92f)
                    : new Color(accent.R * 0.75f, accent.G * 0.75f, accent.B * 0.75f, 0.58f * alpha)));

        _cardBox.BgColor = bg;
        _cardBox.BorderColor = borderColor;
        _cardBox.SetBorderWidthAll(isSelected || isHovered ? 2 : 1);
        _cardBox.BorderWidthLeft = 5;
        DrawStyleBox(_cardBox, rect);

        // Explicit colored left accent strip for clear status readability.
        DrawRect(
            new Rect2(rect.Position.X + 1f, rect.Position.Y + 4f, 4f, rect.Size.Y - 8f),
            new Color(accent.R, accent.G, accent.B, 0.95f * alpha));

        // Status indicator dot on line 1.
        Vector2 dotPos = new(rect.Position.X + 16f, rect.Position.Y + 21f);
        DrawCircle(dotPos, 4.5f, new Color(accent.R, accent.G, accent.B, alpha));

        // Chain role micro-badge in top-right corner when spotlighted (clarifies parent vs child relation!).
        float titleMaxWidth = rect.Size.X - 34f;
        if (hasSpotlight && !isSelected)
        {
            string? roleTag = null;
            Color roleColor = ModDepTreeStyle.Gold;
            bool isUp = _highlight.UpstreamKeys.Contains(node.Key);
            bool isDown = _highlight.DownstreamKeys.Contains(node.Key);
            if (isUp || isDown)
            {
                bool isProviderDir = _layout?.Direction == MindMapDirection.ProviderToConsumer;
                bool isDependencyOfSelected = isProviderDir ? isUp : isDown;
                roleTag = isDependencyOfSelected
                    ? (_isChinese ? "前置库" : "DEP")
                    : (_isChinese ? "依赖者" : "USER");
                roleColor = isDependencyOfSelected ? ModDepTreeStyle.BadgeUtility : ModDepTreeStyle.BadgeGameplay;

                Vector2 rSz = font.GetStringSize(roleTag, HorizontalAlignment.Left, -1, 11);
                float rx = rect.Position.X + rect.Size.X - rSz.X - 10f;
                titleMaxWidth = MathF.Max(70f, rx - (rect.Position.X + 26f) - 4f);
                DrawString(font, new Vector2(rx, rect.Position.Y + 24f), roleTag, HorizontalAlignment.Left, -1, 11, roleColor);
            }
        }

        // Line 1: Mod DisplayName (or Missing Target title).
        string titleRaw = node.IsMissingPlaceholder
            ? (node.IsOptionalOnlyMissing
                ? (_isChinese ? $"[可选未装] {node.DisplayId}" : $"[Opt Absent] {node.DisplayId}")
                : (_isChinese ? $"[缺失] {node.DisplayId}" : $"[Missing] {node.DisplayId}"))
            : node.DisplayName;
        string title = Ellipsize(font, titleRaw, 14, titleMaxWidth);
        Color titleColor = node.IsMissingPlaceholder
            ? (node.IsOptionalOnlyMissing ? new Color(0.75f, 0.77f, 0.79f, alpha) : new Color(1.0f, 0.56f, 0.54f, alpha))
            : new Color(ModDepTreeStyle.Text.R, ModDepTreeStyle.Text.G, ModDepTreeStyle.Text.B, alpha);
        DrawString(font, new Vector2(rect.Position.X + 27f, rect.Position.Y + 26f), title, HorizontalAlignment.Left, -1, 14, titleColor);

        // Line 2: Compact metadata chips (Status + G1/G0 + Version + Degree / Alert).
        float metaX = rect.Position.X + 14f;
        float metaY = rect.Position.Y + 51f;

        if (node.IsMissingPlaceholder)
        {
            string missMeta = _isChinese
                ? $"被 {node.ReverseDepCount} 个 Mod 引用 · 未在本地/工坊发现"
                : $"Referenced by {node.ReverseDepCount} mod(s) · Not installed";
            missMeta = Ellipsize(font, missMeta, 11, rect.Size.X - 24f);
            DrawString(font, new Vector2(metaX, metaY), missMeta, HorizontalAlignment.Left, -1, 11, new Color(accent.R, accent.G, accent.B, 0.92f * alpha));
            return;
        }

        // Gameplay badge chip [G1] / [G0]
        string gpText = node.AffectsGameplay ? "G1" : "G0";
        Color gpCol = node.AffectsGameplay ? ModDepTreeStyle.BadgeGameplay : ModDepTreeStyle.BadgeUtility;
        DrawString(font, new Vector2(metaX, metaY), gpText, HorizontalAlignment.Left, -1, 11, new Color(gpCol.R, gpCol.G, gpCol.B, alpha));
        metaX += font.GetStringSize(gpText, HorizontalAlignment.Left, -1, 11).X + 7f;

        // Clean version tag (no duplicate "vv"!)
        string ver = MindMapLayoutEngine.FormatVersionTag(node.Version);
        if (!string.IsNullOrEmpty(ver))
        {
            string verShort = Ellipsize(font, ver, 11, 74f);
            DrawString(font, new Vector2(metaX, metaY), verShort, HorizontalAlignment.Left, -1, 11, new Color(ModDepTreeStyle.Muted.R, ModDepTreeStyle.Muted.G, ModDepTreeStyle.Muted.B, alpha));
            metaX += font.GetStringSize(verShort, HorizontalAlignment.Left, -1, 11).X + 8f;
        }

        // Status tag if not Loaded (e.g. 未启用 / 失败)
        if (node.Status.HasValue && node.Status.Value != ModLoadStatus.Loaded)
        {
            string stTxt = ModDepTreeStyle.GetStatusDisplay(node.Status.Value, _isChinese);
            DrawString(font, new Vector2(metaX, metaY), stTxt, HorizontalAlignment.Left, -1, 11, new Color(accent.R, accent.G, accent.B, alpha));
            metaX += font.GetStringSize(stTxt, HorizontalAlignment.Left, -1, 11).X + 8f;
        }

        // Right-aligned compact dependency degree / alert summary.
        string rightBadge;
        Color rightCol;
        if (node.Analysis?.HasCycle == true)
        {
            rightBadge = _isChinese ? "↻循环" : "↻Cycle";
            rightCol = ModDepTreeStyle.StatusError;
        }
        else if (node.Analysis?.HasMissingOrBrokenDep == true)
        {
            rightBadge = _isChinese ? "✕缺/断依赖" : "✕Broken";
            rightCol = ModDepTreeStyle.StatusError;
        }
        else if (node.Analysis?.HasImplicitPeWarning == true)
        {
            rightBadge = _isChinese ? "⚠隐式DLL" : "⚠PE-DLL";
            rightCol = ModDepTreeStyle.StatusWarning;
        }
        else if (node.DepCount > 0 || node.ReverseDepCount > 0)
        {
            rightBadge = _isChinese
                ? $"需{node.DepCount} · 被依{node.ReverseDepCount}"
                : $"dep:{node.DepCount} · by:{node.ReverseDepCount}";
            rightCol = ModDepTreeStyle.Muted;
        }
        else
        {
            rightBadge = _isChinese ? "独立" : "Solo";
            rightCol = new Color(0.55f, 0.58f, 0.60f);
        }

        float availRight = rect.Position.X + rect.Size.X - 10f - metaX;
        if (availRight > 28f)
        {
            string rb = Ellipsize(font, rightBadge, 11, availRight);
            float rbW = font.GetStringSize(rb, HorizontalAlignment.Left, -1, 11).X;
            DrawString(
                font,
                new Vector2(rect.Position.X + rect.Size.X - 10f - rbW, metaY),
                rb,
                HorizontalAlignment.Left,
                -1,
                11,
                new Color(rightCol.R, rightCol.G, rightCol.B, alpha));
        }
    }

    private void DrawLegendHud(Font font)
    {
        float barH = 28f;
        Rect2 barRect = new(8f, Size.Y - barH - 8f, MathF.Max(100f, Size.X - 16f), barH);
        DrawRect(barRect, new Color(0.06f, 0.066f, 0.076f, 0.88f));
        DrawRect(barRect, new Color(0.55f, 0.46f, 0.28f, 0.45f), false, 1f);

        float x = barRect.Position.X + 12f;
        float cy = barRect.Position.Y + barH * 0.5f;
        float textY = barRect.Position.Y + 19f;

        void AddItem(Color col, bool dashed, string label)
        {
            if (dashed)
            {
                DrawLine(new Vector2(x, cy), new Vector2(x + 7f, cy), col, 2.2f, true);
                DrawLine(new Vector2(x + 11f, cy), new Vector2(x + 18f, cy), col, 2.2f, true);
            }
            else
            {
                DrawLine(new Vector2(x, cy), new Vector2(x + 18f, cy), col, 2.2f, true);
            }
            x += 23f;
            DrawString(font, new Vector2(x, textY), label, HorizontalAlignment.Left, -1, 12, ModDepTreeStyle.Text);
            x += font.GetStringSize(label, HorizontalAlignment.Left, -1, 12).X + 14f;
        }

        AddItem(ModDepTreeStyle.Gold, false, _isChinese ? "显式依赖" : "Declared Dep");
        AddItem(ModDepTreeStyle.StatusWarning, true, _isChinese ? "隐式DLL" : "Implicit DLL");
        AddItem(ModDepTreeStyle.StatusDisabled, true, _isChinese ? "可选/未启用" : "Optional/Disabled");
        AddItem(ModDepTreeStyle.StatusError, false, _isChinese ? "缺失/冲突/循环" : "Missing/Conflict/Cycle");

        string dirHint = _layout?.Direction == MindMapDirection.ProviderToConsumer
            ? (_isChinese ? "方向：基座库 ──► 上层Mod" : "Flow: Base Lib ──► Consumer")
            : (_isChinese ? "方向：Mod ──► 所需前置" : "Flow: Mod ──► Dependency");
        string zoomTxt = $"{dirHint}  |  {Mathf.RoundToInt(_zoom * 100f)}%";
        float zW = font.GetStringSize(zoomTxt, HorizontalAlignment.Left, -1, 12).X;
        if (barRect.Position.X + barRect.Size.X - zW - 12f > x + 10f)
        {
            DrawString(
                font,
                new Vector2(barRect.Position.X + barRect.Size.X - zW - 12f, textY),
                zoomTxt,
                HorizontalAlignment.Left,
                -1,
                12,
                ModDepTreeStyle.Gold);
        }
    }

    private static (Color Color, bool Dashed) GetEdgeVisualStyle(DependencyEdge edge, bool isBackEdge)
    {
        if (isBackEdge || edge.Issue is EdgeIssueKind.CircularDependency
            or EdgeIssueKind.MissingTarget
            or EdgeIssueKind.TargetFailed
            or EdgeIssueKind.IdCaseMismatch)
        {
            if (edge.IsOptional && edge.Issue == EdgeIssueKind.MissingTarget)
            {
                return (ModDepTreeStyle.StatusDisabled, true);
            }
            return (ModDepTreeStyle.StatusError, false);
        }

        if (edge.Issue is EdgeIssueKind.ImplicitUndeclared
            or EdgeIssueKind.ImplicitMissingTarget
            or EdgeIssueKind.VersionTooLow
            or EdgeIssueKind.VersionUnparseable)
        {
            bool isImplicit = edge.Issue is EdgeIssueKind.ImplicitUndeclared or EdgeIssueKind.ImplicitMissingTarget;
            return (ModDepTreeStyle.StatusWarning, isImplicit);
        }

        if (edge.Issue is EdgeIssueKind.TargetDisabled or EdgeIssueKind.TargetNotLoaded)
        {
            return (edge.IsOptional ? ModDepTreeStyle.StatusDisabled : ModDepTreeStyle.StatusError, true);
        }

        if (edge.IsOptional)
        {
            return (ModDepTreeStyle.BadgeUtility, true);
        }

        return (ModDepTreeStyle.Gold, false);
    }

    private static Vector2 EvalCubic(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float u = 1f - t;
        float tt = t * t;
        float uu = u * u;
        float uuu = uu * u;
        float ttt = tt * t;
        return uuu * p0 + 3f * uu * t * p1 + 3f * u * tt * p2 + ttt * p3;
    }

    private static string Ellipsize(Font font, string text, int fontSize, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 12f) return string.Empty;
        if (font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X <= maxWidth)
        {
            return text;
        }

        int lo = 1;
        int hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            string cand = text[..mid] + "…";
            if (font.GetStringSize(cand, HorizontalAlignment.Left, -1, fontSize).X <= maxWidth)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return text[..Math.Max(1, lo)] + "…";
    }
}
