using UnityEngine;

namespace ModManager;

// The look of the window: dark slate surfaces, warm off-white text, one campfire-amber accent.
// IMGUI has no rounded shapes, so each surface is a small generated texture stretched with 9-slice borders.
static partial class ManagerUI
{
    static GUIStyle _dim, _bg, _panel, _row, _rowHover, _rowSel, _btn, _btnOn, _tabBtn, _tabOn, _bar, _field, _fieldFocus,
        _title, _h2, _h2Wrap, _text, _muted, _wrap, _placeholder, _ok, _bad, _warn, _okLeft, _warnLeft, _tag,
        _pillOk, _pillWarn, _badge, _badgeOld, _thumbText, _accent, _switchOn, _switchOff, _knob, _none, _scroll, _scrollThumb,
        _maskRow, _maskHover, _maskSel, _maskPanel;

    static readonly Color Cream = Rgb(236, 233, 226), Muted = Rgb(139, 152, 166), Amber = Rgb(232, 164, 74), Ink = Rgb(26, 18, 8),
        Green = Rgb(128, 200, 140), Red = Rgb(230, 112, 100),
        Back = Rgb(12, 17, 23, 0.98f), Surface = Rgb(19, 26, 34), Card = Rgb(27, 36, 47), CardHover = Rgb(35, 47, 60), CardSel = Rgb(45, 58, 73),
        Line = Rgb(255, 255, 255, 0.09f);

    static Color Rgb(int r, int g, int b, float a = 1) => new(r / 255f, g / 255f, b / 255f, a);
    static Color Alpha(Color c, float a) => new(c.r, c.g, c.b, a);

    static Font _font;

    static void EnsureStyles()
    {
        if (_bg != null && _bg.normal.background != null) return;
        try { _font = Font.CreateDynamicFontFromOSFont("Segoe UI", 15); _font.hideFlags = HideFlags.HideAndDontSave; }
        catch (Exception e) { _font = null; Plugin.Log.Warning("OS font unavailable, using the default one: " + e.Message); }

        _dim = Shape(new Color(0.02f, 0.03f, 0.05f, 0.72f), 0);
        _bg = Shape(Back, 18, Line);
        _panel = Shape(Surface, 12);
        _bar = Shape(Surface, 10);
        _row = Shape(Card, 10);
        _rowHover = Shape(CardHover, 10);
        _rowSel = Shape(CardSel, 10, Alpha(Amber, 0.75f));
        _field = Shape(Surface, 10, Line);
        _fieldFocus = Shape(Surface, 10, Amber);
        _accent = Shape(Amber, 3);

        _btn = Button(Card, CardHover, Cream, Line);
        _btnOn = Button(Amber, Rgb(246, 184, 98), Ink);
        _tabBtn = Button(Alpha(Surface, 0), CardHover, Muted);
        _tabOn = Button(CardSel, CardSel, Cream);

        _title = Label(Cream, 28, FontStyle.Bold);
        _h2 = Label(Cream, 17, FontStyle.Bold);
        _h2Wrap = Label(Cream, 16, FontStyle.Bold); _h2Wrap.wordWrap = true; _h2Wrap.alignment = TextAnchor.UpperLeft;
        _text = Label(Cream, 15);
        _muted = Label(Muted, 14);
        _placeholder = Label(Alpha(Muted, 0.7f), 15);
        _wrap = Label(Rgb(205, 209, 214), 15); _wrap.wordWrap = true; _wrap.alignment = TextAnchor.UpperLeft;
        _ok = Label(Green, 15, FontStyle.Bold);
        _bad = Label(Red, 15, FontStyle.Bold);
        _warn = Label(Amber, 14, FontStyle.Bold);
        _ok.alignment = _warn.alignment = TextAnchor.MiddleCenter;
        _okLeft = Label(Green, 15, FontStyle.Bold);
        _warnLeft = Label(Amber, 14, FontStyle.Bold);
        _tag = Label(Muted, 13);
        _thumbText = Label(Muted, 18, FontStyle.Bold); _thumbText.wordWrap = true; _thumbText.alignment = TextAnchor.MiddleCenter;

        _pillOk = Pill(Alpha(Green, 0.14f), Green);
        _pillWarn = Pill(Alpha(Amber, 0.14f), Amber);
        _badge = Pill(new Color(0.03f, 0.05f, 0.07f, 0.85f), Cream);
        _badgeOld = Pill(new Color(0.03f, 0.05f, 0.07f, 0.85f), Amber);
        _switchOn = Shape(Amber, 11);
        _switchOff = Shape(CardSel, 11);
        _knob = Shape(Cream, 8);

        _maskRow = Mask(Card, 10);
        _maskHover = Mask(CardHover, 10);
        _maskSel = Mask(CardSel, 10);
        _maskPanel = Mask(Surface, 10);

        _none = new GUIStyle();
        _scroll = Shape(Alpha(Cream, 0.04f), 3); _scroll.fixedWidth = 8;
        _scrollThumb = Shape(Alpha(Cream, 0.22f), 3); _scrollThumb.fixedWidth = 8;
    }

    /// <summary>An antialiased rounded rectangle, optionally with a 1 px outline. Inverted = only the corners outside it (hides an image's square corners).</summary>
    static Texture2D Rounded(Color fill, int radius, Color? stroke, bool inverted)
    {
        int n = radius * 2 + 4;
        var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        float half = n / 2f;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float qx = Mathf.Abs(x + 0.5f - half) - half + radius, qy = Mathf.Abs(y + 0.5f - half) - half + radius;
                // signed distance to the outline: negative inside
                float d = new Vector2(Mathf.Max(qx, 0), Mathf.Max(qy, 0)).magnitude + Mathf.Min(Mathf.Max(qx, qy), 0) - radius;
                float inside = radius == 0 ? 1 : Mathf.Clamp01(0.5f - d);
                var c = stroke is { } s && d > -1.5f ? Color.Lerp(fill, s, s.a) : fill;
                if (stroke is { } o && d > -1.5f) c.a = Mathf.Max(fill.a, o.a);
                c.a *= inverted ? 1 - inside : inside;
                t.SetPixel(x, y, c);
            }
        t.Apply();
        return t;
    }

    static void Set(GUIStyleState s, Texture2D bg, Color fg) { s.background = bg; s.textColor = fg; }

    static void Slice(GUIStyle s, int radius)
    {
        int b = radius == 0 ? 0 : radius + 1;
        s.border.left = s.border.right = s.border.top = s.border.bottom = b;
        s.margin.left = s.margin.right = s.margin.top = s.margin.bottom = 0;
        s.padding.left = s.padding.right = s.padding.top = s.padding.bottom = 0;
        if (_font != null) s.font = _font;
    }

    static GUIStyle Shape(Color c, int radius, Color? stroke = null)
    {
        var s = new GUIStyle(GUI.skin.box);
        Set(s.normal, Rounded(c, radius, stroke, false), Cream);
        Slice(s, radius);
        return s;
    }

    static GUIStyle Mask(Color behind, int radius)
    {
        var s = new GUIStyle(GUI.skin.box);
        Set(s.normal, Rounded(behind, radius, null, true), Cream);
        Slice(s, radius);
        return s;
    }

    static GUIStyle Pill(Color bg, Color fg)
    {
        var s = Shape(bg, 10);
        s.normal.textColor = fg;
        s.fontSize = 12; s.fontStyle = FontStyle.Bold; s.alignment = TextAnchor.MiddleCenter;
        return s;
    }

    static GUIStyle Button(Color bg, Color hover, Color fg, Color? stroke = null)
    {
        var s = new GUIStyle(GUI.skin.button);
        Slice(s, 9);
        s.fontSize = 14; s.fontStyle = FontStyle.Bold; s.alignment = TextAnchor.MiddleCenter;
        var n = Rounded(bg, 9, stroke, false);
        var h = Rounded(hover, 9, stroke, false);
        var hoverText = fg == Muted ? Cream : fg;
        Set(s.normal, n, fg);
        Set(s.hover, h, hoverText);
        Set(s.active, h, hoverText);
        Set(s.focused, n, fg);
        return s;
    }

    static GUIStyle Label(Color c, int size, FontStyle st = FontStyle.Normal)
    {
        var s = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = st, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
        s.normal.textColor = c;
        if (_font != null) s.font = _font;
        return s;
    }
}
