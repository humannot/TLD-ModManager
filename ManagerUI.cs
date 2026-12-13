using System.Diagnostics;
using Il2Cpp;
using UnityEngine;

namespace ModManager;

// The IMGUI window; its colours and shapes are in Theme.cs.
// Kept out of Plugin so Unity types are only touched once the game is running.
// GUI.TextField is unusable here (the game strips UnityEngine.TextEditor), so the search box reads keys itself.
static partial class ManagerUI
{
    // a class, not a record: records emit NullableAttribute, which Il2Cppmscorlib hides
    sealed class Row { public string Key; public ModEntry E; public InstalledMod I; public Row(string k, ModEntry e, InstalledMod i) { Key = k; E = e; I = i; } }

    static bool _open, _restartNeeded, _errLogged, _searchFocus;
    static int _tab;
    static string _search = "", _sel = "", _section = "", _rowsSection;
    static volatile bool _busy;
    static volatile string _status = "";
    static Vector2 _listScroll, _descScroll;

    static List<Row> _rows = new();
    static object _rowsInstalled, _rowsCatalog;
    static int _rowsTab = -1, _rowsSort = -1, _updates;
    static string _rowsSearch = "";

    // ---------------- input ----------------

    public static void Update()
    {
        if (Plugin.Core == null) return;
        if (Input.GetKeyDown(KeyCode.F8) && Plugin.Asked.Value) Toggle();
        // Esc leaves the search box first, then closes the window
        if (_open && Input.GetKeyDown(KeyCode.Escape)) { if (_searchFocus) _searchFocus = false; else Toggle(); }
        if (_open || !Plugin.Asked.Value) { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; }
        MenuDiagnostic();
        if (_open) { Img.Pump(); ListNavigation(); }
    }

    // Twice a second in the main menu: make sure the Mod Manager item is there and in the current language
    // (the menu may have been built before our patch, rebuilt since, or the language may have changed).
    static float _nextDiag;
    static void MenuDiagnostic()
    {
        if (Time.realtimeSinceStartup < _nextDiag || !InMainMenu) return;
        _nextDiag = Time.realtimeSinceStartup + 0.5f;
        try
        {
            var panel = InterfaceManager.GetPanel<Panel_MainMenu>();
            if (panel == null || panel.m_BasicMenu == null || panel.m_BasicMenu.m_ItemModelList == null || panel.m_BasicMenu.m_ItemModelList.Count == 0) return;
            MenuPatch.Ensure(panel);
        }
        catch (Exception e) { _nextDiag += 30f; Plugin.Log.Warning("[menu] ensure failed: " + e.Message); }
    }

    /// <summary>Called by the main-menu "Mod Manager" item.</summary>
    public static void OpenFromMenu()
    {
        if (!Plugin.Asked.Value) return;
        _open = true;
        SetNgui(false);
    }

    static void Toggle()
    {
        _open = !_open;
        SetNgui(!_open);
    }

    static bool _nguiOn = true;
    static void SetNgui(bool on)
    {
        // NGUI would otherwise also receive the clicks that land on our window
        _nguiOn = on;
        try { foreach (var c in UnityEngine.Object.FindObjectsByType<UICamera>(FindObjectsSortMode.None)) c.enabled = on; }
        catch (Exception e) { Plugin.Log.Warning("UICamera: " + e.Message); }
    }

    static bool Btn(Rect r, string text, GUIStyle s) => GUI.Button(r, L.T(text), s);
    /// <summary>Width a button needs for its text (bold capitals, about 11 px a character at the 15 px font) so labels are never cut.</summary>
    static float BtnW(string text, float min) => Mathf.Max(min, L.T(text).Length * 11f + 36f);
    static void Lbl(Rect r, string text, GUIStyle s) => GUI.Label(r, L.T(text), s);

    // the scene's name is not "MainMenu" in every edition, so ask the game
    static bool InMainMenu { get { try { return GameManager.IsMainMenuActive(); } catch { return false; } } }

    // ---------------- drawing ----------------

    public static void Draw()
    {
        GUIStyle oldBar = null, oldThumb = null;
        try
        {
            if (Plugin.Core == null) return;
            EnsureStyles();
            oldBar = GUI.skin.verticalScrollbar; oldThumb = GUI.skin.verticalScrollbarThumb;
            GUI.skin.verticalScrollbar = _scroll; GUI.skin.verticalScrollbarThumb = _scrollThumb;
            DrawAll();
        }
        catch (Exception e)
        {
            if (_errLogged) return; // OnGUI runs several times a frame: log once, not thousands of times
            _errLogged = true;
            Plugin.Log.Error("UI error: " + e);
        }
        finally
        {
            if (oldBar != null) { GUI.skin.verticalScrollbar = oldBar; GUI.skin.verticalScrollbarThumb = oldThumb; }
        }
    }

    static void DrawAll()
    {
        RefreshRows();

        if (!Plugin.Asked.Value) { DrawFirstRun(); return; }
        if (!_open) return;

        GUI.Box(new Rect(0, 0, Screen.width, Screen.height), "", _dim);
        const float margin = 28, pad = 26;
        float w = Screen.width - 2 * margin, h = Screen.height - 2 * margin;
        var r = new Rect(margin, margin, w, h);
        GUI.Box(r, "", _bg);
        var core = Plugin.Core;

        // header: title with a summary under it; auto-update switch, self-update and close on the right
        float x = r.x + pad, y = r.y + 18, right = r.xMax - pad;
        GUI.Box(new Rect(x, y + 6, 5, 44), "", _accent);
        Lbl(new Rect(x + 18, y, 420, 36), "MOD MANAGER", _title);
        GUI.Label(new Rect(x + 18, y + 36, 520, 20), (core.GameVersion.Length > 0 ? "The Long Dark " + core.GameVersion + "   •   " : "") + (core.UseTldmods ? "tldmods.net + GitHub" : "GitHub"), _muted);
        if (Btn(new Rect(right - 40, y + 8, 40, 40), "✕", _btn)) Toggle();
        float selfW = BtnW("CHECK MANAGER UPDATE", 200);
        if (Btn(new Rect(right - 50 - selfW, y + 8, selfW, 40), "CHECK MANAGER UPDATE", _btn)) CheckSelfUpdate();
        bool auto = Plugin.AutoUpdate.Value;
        if (Switch(right - 70 - selfW, y + 8, "Update on launch", auto)) Plugin.SetAutoUpdate(!auto);
        if (Switch(right - 80 - selfW - SwitchW("Update on launch"), y + 8, "Connect tldmods.net", core.UseTldmods) && !_busy)
        {
            Plugin.UseTldmods.Value = core.UseTldmods = !core.UseTldmods;
            MelonLoader.MelonPreferences.Save();
            Run(L.T("Loading catalog"), () => core.Refresh(catalog: true, force: false), changesFiles: false);
        }
        y += 76;

        // tabs as one segmented control
        string[] tabs = { L.T("INSTALLED") + $"   {core.Installed.Count}", L.T("MOD CATALOG") + $"   {core.Catalog.Count(e => !core.Installed.ContainsKey(e.Name))}", L.T("UPDATES") + $"   {_updates}" };
        float tabsW = 8;
        foreach (var t in tabs) tabsW += BtnW(t, 150) + 4;
        GUI.Box(new Rect(x, y, tabsW - 4, 44), "", _bar);
        float tx = x + 4;
        for (int i = 0; i < tabs.Length; i++)
        {
            float bw = BtnW(tabs[i], 150);
            if (Btn(new Rect(tx, y + 4, bw, 36), tabs[i], _tab == i ? _tabOn : _tabBtn)) { _tab = i; _listScroll = Vector2.zero; }
            if (_tab == i) GUI.Box(new Rect(tx + bw / 2 - 18, y + 36, 36, 3), "", _accent);
            tx += bw + 4;
        }
        if (_tab == 1) DrawSections(core, tx + 16, y + 4, right);
        y += 56;

        // left: refresh the catalog (an icon) and the search filling the room up to the sort order, which ends at the list's right edge;
        // the mod catalog also gets the tiles / list switch
        float listW = Mathf.Floor(w * 0.57f), bodyH = r.yMax - y - 40 - 104;
        if (Btn(new Rect(x, y, 34, 30), "", _btn)) Run(L.T("Loading catalog"), () => core.Refresh(catalog: true, force: true), changesFiles: false);
        DrawRefreshIcon(new Rect(x + 7, y + 5, 20, 20));
        string[] sorts = { "NAME", "UPDATED", "AUTHOR" };
        var sortLabels = new string[sorts.Length];
        float sl = L.T("SORT BY").Length * 9f + 10, total = sl + 8;
        for (int i = 0; i < sorts.Length; i++)
        {
            sortLabels[i] = L.T(sorts[i]) + (_sort == i ? (SortDescending ? "  ↓" : "  ↑") : "");
            total += BtnW(sortLabels[i], 100) + (i < sorts.Length - 1 ? 6 : 0);
        }
        float sx = x + listW - total;
        SearchField(new Rect(x + 42, y, Mathf.Max(120, sx - 16 - (x + 42)), 30));
        Lbl(new Rect(sx, y + 4, sl, 22), "SORT BY", _muted);
        sx += sl + 8;
        for (int i = 0; i < sorts.Length; i++)
        {
            bool on = _sort == i;
            float bw = BtnW(sortLabels[i], 100);
            if (Btn(new Rect(sx, y, bw, 30), sortLabels[i], on ? _tabOn : _tabBtn))
            {
                if (on) _sortFlip = !_sortFlip; else { _sort = i; _sortFlip = false; }
                _listScroll = Vector2.zero;
            }
            sx += bw + 6;
        }
        if (_tab == 1 && Btn(new Rect(right - 160, y, 160, 30), Plugin.TileView.Value ? "VIEW: TILES" : "VIEW: LIST", _btn))
        {
            Plugin.TileView.Value = !Plugin.TileView.Value;
            MelonLoader.MelonPreferences.Save();
            _listScroll = Vector2.zero;
        }
        y += 40;
        DrawList(new Rect(x, y, listW, bodyH));
        DrawDetails(new Rect(x + listW + 16, y, right - (x + listW + 16), bodyH));
        DrawBottom(new Rect(x, r.yMax - 64, right - x, 42));
    }

    /// <summary>A sliding switch with its label to the left, ending at <paramref name="right"/>. True when clicked.</summary>
    static float SwitchW(string label) => L.T(label).Length * 8f + 16 + 76;

    static bool Switch(float right, float y, string label, bool on)
    {
        float lw = L.T(label).Length * 8f + 16, w = lw + 76;
        var r = new Rect(right - w, y, w, 40);
        GUI.Box(r, "", _bar);
        Lbl(new Rect(r.x + 14, r.y, lw, r.height), label, _text);
        var track = new Rect(r.xMax - 58, r.y + 8, 44, 24);
        GUI.Box(track, "", on ? _switchOn : _switchOff);
        GUI.Box(new Rect(on ? track.xMax - 21 : track.x + 3, track.y + 3, 18, 18), "", _knob);
        return GUI.Button(r, "", _none);
    }

    // the Discord channel a mod was posted in, then the mods only found on GitHub; the switch shows once there is more than one of them
    static readonly (string cat, string label)[] Sections =
    {
        ("", "ALL"), ("New mod releases", "NEW"), ("Untested mod releases", "UNTESTED"), ("Probational mod releases", "PROBATIONAL"),
        ("Contributor mod releases", "CONTRIBUTOR"), ("GitHub", "GITHUB"),
    };
    static (string cat, string label)[] _present = Array.Empty<(string, string)>();
    static object _presentFor;

    static void DrawSections(Core core, float x, float y, float right)
    {
        if (!ReferenceEquals(_presentFor, core.Catalog))
        {
            _presentFor = core.Catalog;
            var cats = new HashSet<string>();
            foreach (var e in core.Catalog) cats.UnionWith(e.Categories); // a SelectMany lambda here needs NullableAttribute, which the game's mscorlib hides
            _present = Sections.Where(s => s.cat == "" || cats.Contains(s.cat)).ToArray();
            if (!_present.Any(s => s.cat == _section)) _section = "";
        }
        if (_present.Length <= 2) return;
        float total = _present.Sum(s => BtnW(s.label, 70) + 4) - 4, sx = Mathf.Max(x, right - total);
        foreach (var (cat, label) in _present)
        {
            float bw = BtnW(label, 70);
            if (Btn(new Rect(sx, y, bw, 36), label, _section == cat ? _tabOn : _tabBtn)) { _section = cat; _listScroll = Vector2.zero; }
            sx += bw + 4;
        }
    }

    static int _sort; static bool _sortFlip; // 0 name, 1 updated, 2 author; each has a natural direction that a second click reverses
    static bool SortDescending => (_sort == 1) ^ _sortFlip; // newest update first by default

    static void SearchField(Rect r)
    {
        var e = Event.current;
        if (e.type == EventType.MouseDown) _searchFocus = r.Contains(e.mousePosition);
        GUI.Box(r, "", _searchFocus ? _fieldFocus : _field);
        bool caret = _searchFocus && (int)(Time.realtimeSinceStartup * 2) % 2 == 0;
        var inner = new Rect(r.x + 14, r.y, r.width - 28, r.height);
        if (_search.Length == 0 && !_searchFocus) Lbl(inner, "Search mods...", _placeholder);
        else GUI.Label(inner, _search + (caret ? "|" : ""), _text);
        if (!_searchFocus || e.type != EventType.KeyDown) return;
        if (e.keyCode == KeyCode.Backspace) { if (_search.Length > 0) _search = _search.Substring(0, _search.Length - 1); e.Use(); }
        else if (e.keyCode == KeyCode.Return) { _searchFocus = false; e.Use(); }
        else if (e.character >= ' ' && e.character != (char)127) { _search += e.character; e.Use(); }
    }

    static void DrawFirstRun()
    {
        if (_nguiOn) SetNgui(false); // UICameras can appear after the first frame, so keep them off until answered
        GUI.Box(new Rect(0, 0, Screen.width, Screen.height), "", _dim);
        float w = Mathf.Min(620, Screen.width - 40), h = 270;
        var r = new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h);
        GUI.Box(r, "", _bg);
        Lbl(new Rect(r.x + 24, r.y + 20, w - 48, 34), "AUTO-UPDATE MODS", _title);
        Lbl(new Rect(r.x + 24, r.y + 66, w - 48, 120),
            "Check for new versions and update your installed mods every time the game starts?\n\n" +
            "Updating starts from the next launch. You can change this any time in the mod manager (Mod Manager in the main menu, or F8).", _wrap);
        float bw = (w - 48 - 16) / 2, by = r.yMax - 64;
        bool? answer = null;
        if (Btn(new Rect(r.x + 24, by, bw, 42), "YES, UPDATE", _btnOn)) answer = true;
        if (Btn(new Rect(r.x + 24 + bw + 16, by, bw, 42), "NO", _btn)) answer = false;
        if (answer is bool on)
        {
            Plugin.SetAutoUpdate(on);
            SetNgui(!_open);
        }
    }

    const float ListRowH = 70;
    static float _listViewH, _navNext;

    /// <summary>Up / Down arrows select the previous / next mod of the list view and keep it in sight; holding a key repeats.</summary>
    static void ListNavigation()
    {
        if (!_open || _searchFocus || _rows.Count == 0 || (_rowsTab == 1 && Plugin.TileView.Value)) return;
        int dir = Input.GetKey(KeyCode.DownArrow) ? 1 : Input.GetKey(KeyCode.UpArrow) ? -1 : 0;
        if (dir == 0) return;
        bool first = Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.UpArrow);
        if (!first && Time.realtimeSinceStartup < _navNext) return;
        _navNext = Time.realtimeSinceStartup + (first ? 0.4f : 0.06f);
        int cur = _rows.FindIndex(r => r.Key == _sel);
        int i = cur < 0 ? (dir > 0 ? 0 : _rows.Count - 1) : Mathf.Clamp(cur + dir, 0, _rows.Count - 1);
        if (i == cur) return;
        _sel = _rows[i].Key;
        _descScroll = Vector2.zero;
        float top = i * ListRowH, bottom = top + ListRowH;
        if (top < _listScroll.y) _listScroll.y = top;
        else if (bottom > _listScroll.y + _listViewH) _listScroll.y = bottom - _listViewH;
    }

    static void DrawList(Rect area)
    {
        const float rh = ListRowH;
        _listViewH = area.height;
        GUI.Box(area, "", _panel);
        if (_rows.Count == 0)
        {
            Lbl(new Rect(area.x + 16, area.y + 16, area.width - 32, 30), Plugin.Core.Catalog.Count == 0 ? "Catalog not loaded - no network?" : "Nothing found", _muted);
            return;
        }
        // _rowsTab, not _tab: a tab button clicked earlier this frame changes _tab before the rows are rebuilt
        if (_rowsTab == 1 && Plugin.TileView.Value) { DrawTiles(area); return; }
        area = new Rect(area.x + 8, area.y + 8, area.width - 12, area.height - 16);
        _listViewH = area.height;
        var view = new Rect(0, 0, area.width - 14, _rows.Count * rh);
        _listScroll = GUI.BeginScrollView(area, _listScroll, view);
        int first = Mathf.Max(0, (int)(_listScroll.y / rh)), last = Mathf.Min(_rows.Count, first + (int)(area.height / rh) + 2);
        for (int i = first; i < last; i++) DrawRow(_rows[i], new Rect(0, i * rh, view.width, rh - 6));
        GUI.EndScrollView();
    }

    // Tiles like tldmods.net: preview image on top, name, author and the install button below. Only the mod catalog tab uses them.
    static void DrawTiles(Rect area)
    {
        const float gap = 12, footer = 116; // two lines of title, the author and the install button
        area = new Rect(area.x + 10, area.y + 10, area.width - 14, area.height - 20);
        int cols = Mathf.Max(3, (int)((area.width - 20) / 260)); // wider window, more tiles per row
        float tw = (area.width - 14 - gap * (cols - 1)) / cols, ih = Mathf.Floor(tw * 9f / 16f), th = ih + footer;
        int rowsN = (_rows.Count + cols - 1) / cols;
        var view = new Rect(0, 0, area.width - 14, rowsN * (th + gap));
        _listScroll = GUI.BeginScrollView(area, _listScroll, view);
        int first = Mathf.Max(0, (int)(_listScroll.y / (th + gap))), last = Mathf.Min(rowsN, first + (int)(area.height / (th + gap)) + 2);
        for (int ri = first; ri < last; ri++)
            for (int c = 0; c < cols && ri * cols + c < _rows.Count; c++)
                DrawTile(_rows[ri * cols + c], new Rect(c * (tw + gap), ri * (th + gap), tw, th), ih);
        GUI.EndScrollView();
    }

    /// <summary>Card background for a row or tile and the matching mask that rounds an image lying on it.</summary>
    static GUIStyle CardBox(Rect r, bool selected)
    {
        bool hover = r.Contains(Event.current.mousePosition);
        GUI.Box(r, "", selected ? _rowSel : hover ? _rowHover : _row);
        return selected ? _maskSel : hover ? _maskHover : _maskRow;
    }

    static void DrawTile(Row row, Rect r, float imgH)
    {
        var e = row.E;
        if (e == null) return;
        var mask = CardBox(r, row.Key == _sel);
        DrawBanner(e, new Rect(r.x + 6, r.y + 6, r.width - 12, imgH - 6), mask);
        Lbl(new Rect(r.x + 12, r.y + imgH + 8, r.width - 24, 44), e.Title, _h2Wrap);
        Lbl(new Rect(r.x + 12, r.y + imgH + 54, r.width - 24, 20), e.Author, _muted);
        var btn = new Rect(r.x + 10, r.yMax - 40, r.width - 20, 30);
        if (e.CanInstall) { if (Btn(btn, "INSTALL", _btnOn)) InstallWithDeps(e); }
        else GUI.Box(btn, L.T("MANUAL"), _pillWarn);
        if (GUI.Button(new Rect(r.x, r.y, r.width, r.height - 44), "", _none)) { _sel = row.Key; _descScroll = Vector2.zero; }
    }

    static bool _noDrawTexture;
    static Texture2D _refreshIcon;

    /// <summary>A circular arrow drawn into a texture (the game font has no arrow glyph to rely on).</summary>
    static Texture2D RefreshIcon()
    {
        if (_refreshIcon != null) return _refreshIcon;
        const int n = 48;
        const float inner = 15f, outer = 20f, mid = (inner + outer) / 2, gapFrom = 25f, gapTo = 62f; // degrees: the ring is open between these, the arrowhead fills the opening
        float c = (n - 1) / 2f;
        Vector2 At(float deg, float rad) => new Vector2(c + rad * Mathf.Cos(deg * Mathf.Deg2Rad), c + rad * Mathf.Sin(deg * Mathf.Deg2Rad));
        Vector2 tip = At(gapFrom - 6, mid), b1 = At(gapTo + 2, mid - 7), b2 = At(gapTo + 2, mid + 7);
        float Side(Vector2 p, Vector2 a, Vector2 b) => (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
        var px = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                var p = new Vector2(x, y);
                float d = Vector2.Distance(p, new Vector2(c, c));
                float deg = Mathf.Atan2(y - c, x - c) * Mathf.Rad2Deg; if (deg < 0) deg += 360;
                float a = deg > gapFrom && deg < gapTo ? 0 : Mathf.Clamp01(Mathf.Min(d - inner, outer - d) + 0.5f);
                float s1 = Side(p, tip, b1), s2 = Side(p, b1, b2), s3 = Side(p, b2, tip);
                if (!((s1 < 0 || s2 < 0 || s3 < 0) && (s1 > 0 || s2 > 0 || s3 > 0))) a = 1; // inside the arrowhead
                px[y * n + x] = new Color(0.87f, 0.85f, 0.78f, a);
            }
        _refreshIcon = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
        _refreshIcon.SetPixels(px);
        _refreshIcon.Apply();
        return _refreshIcon;
    }

    static void DrawRefreshIcon(Rect r)
    {
        if (!_noDrawTexture)
        {
            try { GUI.DrawTexture(r, RefreshIcon(), ScaleMode.ScaleToFit); return; }
            catch (Exception ex) { _noDrawTexture = true; Plugin.Log.Warning("GUI.DrawTexture unavailable: " + ex.Message); }
        }
        GUI.Label(r, "R", _text);
    }

    /// <summary>Draws the texture cropped to the rect with rounded corners. False when there is nothing to draw it with.</summary>
    static bool DrawImage(Texture2D tex, Rect r, GUIStyle mask)
    {
        if (tex == null || _noDrawTexture) return false;
        try { GUI.DrawTexture(r, tex, ScaleMode.ScaleAndCrop); }
        catch (Exception ex) { _noDrawTexture = true; Plugin.Log.Warning("GUI.DrawTexture unavailable, using placeholders: " + ex.Message); return false; }
        GUI.Box(r, "", mask);
        return true;
    }

    /// <summary>Preview image, or the mod's name on a dark panel while loading / when it has none, with the tested game version in the corner.</summary>
    static void DrawBanner(ModEntry e, Rect r, GUIStyle mask)
    {
        if (!DrawImage(Img.Get(e.Banner), r, mask))
        {
            GUI.Box(r, "", _panel);
            GUI.Label(new Rect(r.x + 8, r.y + 4, r.width - 16, r.height - 8), e.Title, _thumbText);
        }
        if (e.TestedTld.Length > 0) GUI.Box(new Rect(r.xMax - 84, r.y + 8, 76, 22), "TLD v" + e.TestedTld, Plugin.Core.IsOlderThanGame(e) ? _badgeOld : _badge);
    }

    static void DrawRow(Row row, Rect r)
    {
        var core = Plugin.Core;
        var mask = CardBox(r, row.Key == _sel);
        var e = row.E;
        var title = e?.Title ?? row.Key;
        var thumb = new Rect(r.x + 8, r.y + 7, 89, r.height - 14);
        if (!DrawImage(Img.Get(e?.Banner), thumb, mask))
        {
            GUI.Box(thumb, "", _panel);
            GUI.Label(thumb, title.Length > 0 ? title.Substring(0, 1).ToUpperInvariant() : "?", _thumbText);
        }
        float tx = thumb.xMax + 14;
        Lbl(new Rect(tx, r.y + 9, r.xMax - 288 - tx, 24), title, _h2);
        Lbl(new Rect(tx, r.y + 34, r.xMax - 288 - tx, 20),
            e != null ? e.Author : row.I != null && row.I.IsSelf ? "this plugin" : "not in the catalog", _muted);

        string ver = row.I != null && e != null && core.HasUpdate(row.I) ? $"{row.I.Version} → {e.Version}" : row.I != null && row.I.Version.Length > 0 ? row.I.Version : e != null ? e.Version : "";
        Lbl(new Rect(r.xMax - 278, r.y + 10, 130, 22), ver, e != null && e.Error ? _bad : _muted);
        // the game version the mod was tested on; amber when that is older than the installed game
        if (e != null && e.TestedTld.Length > 0) Lbl(new Rect(r.xMax - 278, r.y + 34, 130, 20), "TLD v" + e.TestedTld, core.IsOlderThanGame(e) ? _warnLeft : _tag);

        // the action button is drawn before the row's click area so it gets the click first
        var btn = new Rect(r.xMax - 142, r.y + 16, 130, r.height - 32);
        if (e != null && row.I == null && e.CanInstall) { if (Btn(btn, "INSTALL", _btn)) InstallWithDeps(e); }
        else if (row.I != null && core.HasUpdate(row.I)) { if (Btn(btn, "UPDATE", _btnOn)) Run(L.T("Updating ") + e.Title, () => core.Install(e)); }
        else if (row.I != null) GUI.Box(btn, L.T(row.I.Disabled ? "DISABLED" : "Installed").ToUpperInvariant(), row.I.Disabled ? _pillWarn : _pillOk);
        else if (e != null) GUI.Box(btn, L.T("MANUAL"), _pillWarn);

        if (Btn(new Rect(r.x, r.y, r.width - 148, r.height), "", _none)) { _sel = row.Key; _descScroll = Vector2.zero; }
    }

    static float _detailsH; // height of the details content from the previous frame: the scroll view needs it before the content is laid out
    const float MaxImageH = 550;

    static void DrawDetails(Rect area)
    {
        GUI.Box(area, "", _panel);
        var core = Plugin.Core;
        var e = core.Find(_sel);
        InstalledMod inst;
        core.Installed.TryGetValue(e != null ? e.Name : _sel, out inst);
        if (e == null && inst == null)
        {
            Lbl(new Rect(area.x + 16, area.y + 16, area.width - 32, 60), "Select a mod from the list", _muted);
            return;
        }

        // laid out from the panel's top-left corner; scrolls when the content (a large image, many dependencies) is taller than the panel
        // the translate button sits at the bottom of the panel (Russian only: the free service is used for Russian; needs a catalog description)
        bool canTranslate = L.Russian && e != null && e.Description.Length > 0;
        var view = canTranslate ? new Rect(area.x, area.y, area.width, area.height - 54) : area;
        _descScroll = GUI.BeginScrollView(view, _descScroll, new Rect(0, 0, view.width - 24, Mathf.Max(_detailsH, view.height)));
        float x = 16, y = 14, w = area.width - 24 - 32;
        Lbl(new Rect(x, y, w, 32), e != null ? e.Title : _sel, _title); y += 38;
        if (e != null && e.Banner != null)
        {
            var tex = Img.Get(e.Banner);
            if (tex != null)
            {
                // full size, shrunk only to fit the panel's width and MaxImageH; a smaller image leaves more room for the content below
                float s = Mathf.Min(1f, w / tex.width, MaxImageH / tex.height);
                float ih = tex.height * s;
                DrawBanner(e, new Rect(x, y, tex.width * s, ih), _maskPanel);
                y += ih + 10;
            }
            else if (!Img.Failed(e.Banner)) { DrawBanner(e, new Rect(x, y, w, 130), _maskPanel); y += 138; } // still loading
        }
        if (e != null)
        {
            Lbl(new Rect(x, y, w, 22), L.T("Author: ") + e.Author, _text); y += 24;
            if (e.Categories.Length > 0) { Lbl(new Rect(x, y, w, 22), string.Join(" / ", e.Categories.Select(L.T)), _muted); y += 24; }
        }
        string catalogVer = e != null && e.Version.Length > 0 ? e.Version : "-";
        string localVer = inst == null ? L.T("no") : inst.Version.Length > 0 ? inst.Version : "?";
        Lbl(new Rect(x, y, w, 22), L.T("Version: ") + catalogVer + "   |   " + L.T("installed: ") + localVer, _text); y += 26;
        if (e != null && e.TestedTld.Length > 0)
        {
            bool older = core.IsOlderThanGame(e);
            Lbl(new Rect(x, y, w, 22), L.T("Game version: ") + "TLD v" + e.TestedTld, older ? _warnLeft : _text); y += 24;
            if (older) { Lbl(new Rect(x, y, w, 22), string.Format(L.T("older than your game (TLD v{0}), may not work"), core.GameVersion), _warnLeft); y += 24; }
        }
        if (e != null && e.FromGitHub) { Lbl(new Rect(x, y, w, 22), "Version and files from the author's GitHub release", _muted); y += 24; }
        if (e != null && e.Error) { Lbl(new Rect(x, y, w, 22), "! Marked as broken on tldmods.net", _bad); y += 24; }

        // dependencies
        if (e != null && e.Dependencies.Length > 0)
        {
            Lbl(new Rect(x, y, w, 22), "DEPENDENCIES", _h2); y += 26;
            foreach (var d in e.Dependencies)
            {
                bool have = core.IsInstalled(d), known = core.Find(d) != null;
                Lbl(new Rect(x + 8, y, w, 22), (have ? "✓  " : "✕  ") + d + (known || have ? "" : "  " + L.T("(not in catalog)")), have ? _okLeft : _bad); y += 22;
            }
            var missing = core.MissingDependencies(e).Count();
            if (missing > 0 && Btn(new Rect(x, y + 4, w, 34), L.T("DOWNLOAD MISSING") + $" ({missing})", _btnOn))
                Run(L.T("Installing dependencies of ") + e.Title, () => core.InstallMissingDependencies(e.Name));
            y += missing > 0 ? 44 : 6;
        }

        // actions
        float bw = (w - 10) / 2;
        if (e != null && e.CanInstall)
        {
            var label = inst == null ? "INSTALL" : core.HasUpdate(inst) ? "UPDATE" : "REINSTALL";
            if (Btn(new Rect(x, y, bw, 36), label, inst == null || core.HasUpdate(inst) ? _btnOn : _btn)) InstallWithDeps(e);
        }
        else if (e != null && Btn(new Rect(x, y, bw, 36), "MOD PAGE", _btn)) Open(e.ModUrl);
        if (inst != null && !inst.IsSelf && Btn(e == null ? new Rect(x, y, w, 36) : new Rect(x + bw + 10, y, bw, 36), "REMOVE", _btn))
            Run(L.T("Removing ") + inst.Key, () => core.Uninstall(inst));
        else if (inst == null && e != null && e.CanInstall && e.ModUrl.Length > 0 && Btn(new Rect(x + bw + 10, y, bw, 36), "MOD PAGE", _btn)) Open(e.ModUrl);
        y += 46;
        // an installed mod keeps its page at hand; without an installable file the first button above already is it
        bool toggle = inst != null && !inst.IsSelf, page = inst != null && e != null && e.CanInstall && e.ModUrl.Length > 0;
        if (toggle && Btn(new Rect(x, y, page ? bw : w, 36), inst.Disabled ? "ENABLE" : "DISABLE", inst.Disabled ? _btnOn : _btn))
            Run(L.T(inst.Disabled ? "Enabling " : "Disabling ") + inst.Key, () => core.SetEnabled(inst, inst.Disabled));
        if (page && Btn(new Rect(toggle ? x + bw + 10 : x, y, toggle ? bw : w, 36), "MOD PAGE", _btn)) Open(e.ModUrl);
        if (toggle || page) y += 46;

        // description
        var desc = e != null ? e.Description : inst.IsSelf ? "This is Mod Manager itself: it updates your other mods and installs new ones from GitHub." : L.T("Files: ") + string.Join(", ", inst.Files);
        float th = _wrap.CalcHeight(new GUIContent(L.T(desc)), w);
        Lbl(new Rect(x, y, w, th), desc, _wrap);
        y += th;
        // the translation goes under the original text
        if (e != null && ShowTranslation.ContainsKey(e.Name) && Translated.TryGetValue(e.Name, out var tr))
        {
            y += 12;
            Lbl(new Rect(x, y, w, 24), "TRANSLATION", _h2); y += 28;
            float trH = _wrap.CalcHeight(new GUIContent(tr), w);
            GUI.Label(new Rect(x, y, w, trH), tr, _wrap);
            y += trH;
        }
        _detailsH = y + 16;
        GUI.EndScrollView();
        if (canTranslate)
        {
            string label = ShowTranslation.ContainsKey(e.Name) ? "HIDE TRANSLATION" : "TRANSLATE DESCRIPTION";
            if (Btn(new Rect(area.x + 16, area.yMax - 46, BtnW(label, 200), 36), label, _btn)) ToggleTranslation(e);
        }
    }

    static void DrawBottom(Rect r)
    {
        var core = Plugin.Core;
        // left: update everything, only where there is something installed to update (not in the catalog)
        if (_rowsTab != 1)
        {
            string upd = L.T("UPDATE ALL") + $" ({_updates})";
            if (Btn(new Rect(r.x, r.y, BtnW(upd, 150), r.height), upd, _updates > 0 ? _btnOn : _btn) && _updates > 0)
                Run(L.T("Updating all mods"), () => core.UpdateAll(onlyAutoUpdate: false));
        }
        // right: the mods folder next to the restart button
        float rw = BtnW("RESTART GAME", 200), ow = BtnW("OPEN MODS FOLDER", 150);
        if (Btn(new Rect(r.xMax - rw, r.y, rw, r.height), "RESTART GAME", _restartNeeded ? _btnOn : _btn)) Restart();
        if (Btn(new Rect(r.xMax - rw - 8 - ow, r.y, ow, r.height), "OPEN MODS FOLDER", _btn)) Open(core.ModsDir);
        var status = _busy ? _status + "  " + L.T("please wait...") : _restartNeeded && _status.Length == 0 ? L.T("Changes apply after a restart") : _status;
        Lbl(new Rect(r.x, r.y - 28, r.width, 24), status, _statusErr ? _bad : _muted);
    }
    // mod name -> Russian description; written by the worker thread, read by OnGUI
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Translated = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ShowTranslation = new();

    static void ToggleTranslation(ModEntry e)
    {
        if (ShowTranslation.TryRemove(e.Name, out _)) return;
        if (Translated.ContainsKey(e.Name)) { ShowTranslation[e.Name] = true; return; }
        Run(L.T("Translating description"), () => { }, changesFiles: false, custom: () =>
        {
            Translated[e.Name] = Plugin.Core.Translate(System.Text.RegularExpressions.Regex.Replace(e.Description, @"</?(b|i|size)\b[^>]*>", ""), "ru");
            ShowTranslation[e.Name] = true;
            return L.T("Description translated (machine translation by MyMemory)");
        });
    }

    // ---------------- data ----------------

    static void RefreshRows()
    {
        var core = Plugin.Core;
        var sortKey = _sort * 2 + (_sortFlip ? 1 : 0);
        if (_rowsTab == _tab && _rowsSearch == _search && _rowsSort == sortKey && ReferenceEquals(_rowsInstalled, core.Installed) && ReferenceEquals(_rowsCatalog, core.Catalog) && _rowsSection == _section) return;
        _rowsSection = _section; _rowsTab = _tab; _rowsSearch = _search; _rowsSort = sortKey; _rowsInstalled = core.Installed; _rowsCatalog = core.Catalog;

        var inst = core.Installed;
        _updates = inst.Values.Count(core.HasUpdate);
        IEnumerable<Row> rows = _tab switch
        {
            0 => inst.Values.Select(i => new Row(i.Entry != null ? i.Entry.Name : i.Key, i.Entry, i)).OrderBy(r => r.E != null ? r.E.Title : r.Key, StringComparer.OrdinalIgnoreCase),
            1 => core.Catalog.Where(e => !inst.ContainsKey(e.Name) && (_section.Length == 0 || e.Categories.Contains(_section))).Select(e => new Row(e.Name, e, null)),
            _ => inst.Values.Where(core.HasUpdate).Select(i => new Row(i.Entry.Name, i.Entry, i)),
        };
        var q = _search.Trim();
        if (q.Length > 0)
            rows = rows.Where(r => (r.E != null ? r.E.Title : r.Key).Contains(q, StringComparison.OrdinalIgnoreCase) || r.Key.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                   (r.E != null && r.E.Author.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                                   (r.E != null && r.E.Categories.Any(c => c.Contains(q, StringComparison.OrdinalIgnoreCase))));
        // mods the catalog does not know have no author or date, so they group together at one end
        Func<Row, string> key = _sort switch
        {
            1 => r => r.E != null ? r.E.Updated : "",
            2 => r => r.E != null ? r.E.Author : "",
            _ => r => r.E != null ? r.E.Title : r.Key,
        };
        var cmp = StringComparer.OrdinalIgnoreCase;
        var ordered = SortDescending ? rows.OrderByDescending(key, cmp) : rows.OrderBy(key, cmp);
        _rows = ordered.ThenBy(r => r.E != null ? r.E.Title : r.Key, cmp).ToList();
    }

    // ---------------- actions ----------------

    static void InstallWithDeps(ModEntry e) => Run(L.T("Installing ") + e.Title, () => Plugin.Core.InstallWithDependencies(e.Name));

    static void CheckSelfUpdate() => Run(L.T("Checking for a Mod Manager update"), () => { }, changesFiles: false, custom: () =>
    {
        var core = Plugin.Core;
        var (tag, url) = core.LatestSelf();
        var cur = core.Installed.TryGetValue("ModManager", out var me) ? me.Version : "";
        if (Core.CompareVersions(tag, cur) <= 0) return L.T("Mod Manager is up to date: ") + cur;
        core.InstallSelf(url);
        _restartNeeded = true;
        return L.T("Mod Manager updated to ") + tag.TrimStart('v') + L.T(", restart the game to use it");
    });

    static bool _statusErr;

    /// <param name="custom">Runs instead of <paramref name="act"/> and returns the final status text.</param>
    static void Run(string what, Action act, bool changesFiles = true, Func<string> custom = null)
    {
        if (_busy) return;
        _busy = true; _status = what; _statusErr = false;
        Task.Run(() =>
        {
            try
            {
                if (custom != null) _status = custom();
                else
                {
                    act();
                    _status = what + ": " + L.T(changesFiles ? "done, restart the game" : "done");
                    if (changesFiles) _restartNeeded = true;
                }
            }
            catch (Exception ex) { _status = L.T("Error: ") + ex.Message; _statusErr = true; Plugin.Log.Error(ex.ToString()); }
            finally
            {
                try { Plugin.Core.Scan(); } catch (Exception ex) { Plugin.Log.Error(ex.ToString()); }
                _busy = false;
            }
        });
    }

    static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { _status = L.T("Error: ") + ex.Message; _statusErr = true; }
    }

    static void Restart()
    {
        // wait for this process to exit, then start the exe again (Steam's DRM re-routes it through Steam if needed)
        var exe = Process.GetCurrentProcess().MainModule.FileName.Replace("'", "''");
        var dir = Path.GetDirectoryName(exe);
        // a downloaded Mod Manager update waits in pending/ because the running game locks the plugin: swap it in once the game has exited
        var pend = Path.Combine(Plugin.Core.PendingDir, "Plugins", "ModManager.dll").Replace("'", "''");
        var self = Path.Combine(Plugin.Core.PluginsDir, "ModManager.dll").Replace("'", "''");
        Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -WindowStyle Hidden -Command \"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; if (Test-Path -LiteralPath '{pend}') {{ Copy-Item -LiteralPath '{pend}' -Destination '{self}' -Force; Remove-Item -LiteralPath '{pend}' -Force }}; Start-Process -FilePath '{exe}' -WorkingDirectory '{dir}'\"")
        { UseShellExecute = false, CreateNoWindow = true });
        Application.Quit();
    }
}
