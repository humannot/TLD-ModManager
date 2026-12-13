using MelonLoader;
using MelonLoader.Utils;

[assembly: MelonInfo(typeof(ModManager.Plugin), "ModManager", "1.2.12", "humannot", "https://github.com/humannot/TLD-ModManager")]
[assembly: MelonGame("Hinterland", "TheLongDark")]
[assembly: HarmonyDontPatchAll] // patched by hand in OnApplicationStarted, once the Il2Cpp runtime is ready

namespace ModManager;

// A plugin, not a mod: it runs before Mods/ is loaded, so updates replace files that nothing has locked yet.
public sealed class Plugin : MelonPlugin
{
    internal static Core Core = null!;
    internal static MelonPreferences_Entry<bool> AutoUpdate = null!, Asked = null!, TileView = null!, UseTldmods = null!;
    internal static MelonLogger.Instance Log = null!;

    internal static void SetAutoUpdate(bool on)
    {
        AutoUpdate.Value = on;
        Asked.Value = true;
        MelonPreferences.Save();
    }

    public override void OnPreModsLoaded()
    {
        Log = LoggerInstance;
        var cat = MelonPreferences.CreateCategory("ModManager");
        AutoUpdate = cat.CreateEntry("AutoUpdate", false, description: "Update installed mods at game start");
        Asked = cat.CreateEntry("AskedAutoUpdate", false, description: "The first-run question about auto-update was answered");
        TileView = cat.CreateEntry("TileView", true, description: "Show the mod catalog tab as tiles with preview images (false = list)");
        UseTldmods = cat.CreateEntry("UseTldmods", false, description: "Also use the tldmods.net catalog (false = mods come only from GitHub releases)");
        Core = new Core(MelonEnvironment.GameRootDirectory, s => Log.Msg(s)) { GameVersion = MelonLoader.InternalUtils.UnityInformationHandler.GameVersion ?? "", UseTldmods = UseTldmods.Value };
        try
        {
            if (Core.ApplyPending() is > 0 and var p) Log.Msg($"Applied deferred files: {p}");
            Core.LoadCatalog();
            Core.Scan();
            Log.Msg($"Catalog: {Core.Catalog.Count} mods, installed: {Core.Installed.Count}");
            if (Asked.Value && AutoUpdate.Value && Core.UpdateAll(onlyAutoUpdate: true) is > 0 and var n) Log.Msg($"Updated mods: {n}");
        }
        catch (Exception e) { Log.Error("Auto-update failed: " + e); }

        // in the background: checking a few hundred repositories must not delay the game's start; then every hour while the game runs
        new Thread(() =>
        {
            for (bool first = true; ; first = false)
            {
                try { Core.Refresh(catalog: !first, force: false); Log.Msg($"Catalog with GitHub releases: {Core.Catalog.Count} mods"); }
                catch (Exception e) { Log.Warning("Catalog refresh failed: " + e.Message); }
                Thread.Sleep(TimeSpan.FromHours(1));
            }
        }) { IsBackground = true, Name = "ModManager refresh" }.Start();
    }

    // Il2Cpp types are only patchable once the game runtime is up; same moment mods use for OnInitializeMelon.
    public override void OnApplicationStarted()
    {
        try
        {
            HarmonyInstance.CreateClassProcessor(typeof(MenuPatch.Init)).Patch();
            HarmonyInstance.CreateClassProcessor(typeof(MenuPatch.Click)).Patch();
            HarmonyInstance.CreateClassProcessor(typeof(MenuPatch.Text)).Patch();
        }
        catch (Exception e) { Log.Error("Could not add the main-menu button (F8 still works): " + e); }
    }

    public override void OnUpdate() => ManagerUI.Update();
    public override void OnGUI() => ManagerUI.Draw();
}
