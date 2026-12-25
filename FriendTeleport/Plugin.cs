using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace FriendTeleport;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static IContextMenu ContextMenu { get; set; } = null!;
    [PluginService] private static IAetheryteList Aetherytes { get; set; } = null!;
    [PluginService] private static IDataManager Data { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static ICondition Condition { get; set; } = null!;
    [PluginService] private static IChatGui Chat { get; set; } = null!;

    private record Destination(uint Id, byte SubIndex, string Name, uint Gil);

    public Plugin() => ContextMenu.OnMenuOpened += OnMenuOpened;

    public void Dispose() => ContextMenu.OnMenuOpened -= OnMenuOpened;

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.AddonName != "FriendList") return;
        if (args.Target is not MenuTargetDefault { TargetCharacter: { } friend }) return;

        var zoneId = friend.Location.RowId;
        if (zoneId == 0 || !Data.GetExcelSheet<TerritoryType>().TryGetRow(zoneId, out var zone))
        {
            args.AddMenuItem(Item("Teleport to friend (location unknown)", enabled: false));
            return;
        }

        var zoneName = zone.PlaceName.Value.Name.ToString();
        var (destinations, exact) = FindDestinations(zone);
        if (destinations.Count == 0)
        {
            args.AddMenuItem(Item($"No unlocked aetheryte near {zoneName}", enabled: false));
            return;
        }

        var friendName = friend.Name.ToString();
        var friendWorld = friend.CurrentWorld.RowId;
        var worldName = friend.CurrentWorld.ValueNullable?.Name.ToString() ?? "another world";

        void Go(Destination d) => Teleport(d, friendName, friendWorld, worldName);

        if (destinations.Count == 1)
        {
            var d = destinations[0];
            var label = exact ? $"Teleport to {d.Name}" : $"Teleport near {zoneName} ({d.Name})";
            args.AddMenuItem(Item($"{label} - {d.Gil:N0} gil", _ => Go(d)));
            return;
        }

        // Several aetherytes qualify and the friend list has no coordinates, so let the player pick.
        var parent = Item($"Teleport near {zoneName}", clicked => clicked.OpenSubmenu(
            destinations.Select(d => Item($"{d.Name} - {d.Gil:N0} gil", _ => Go(d))).ToList()));
        parent.IsSubmenu = true;
        args.AddMenuItem(parent);
    }

    private static MenuItem Item(string name, System.Action<IMenuItemClickedArgs>? onClick = null, bool enabled = true) => new()
    {
        Name = name,
        OnClicked = onClick,
        IsEnabled = enabled,
        PrefixChar = 'F',
        PrefixColor = 539,
    };

    // Order: aetherytes in the zone, then the city hub linked by aethernet, then one in the same region.
    private static (List<Destination> List, bool Exact) FindDestinations(TerritoryType zone)
    {
        var sheet = Data.GetExcelSheet<Aetheryte>();
        var unlocked = Aetherytes
            .Where(a => sheet.HasRow(a.AetheryteId))
            .Select(a => (Entry: a, Row: sheet.GetRow(a.AetheryteId)))
            .ToList();

        var matches = unlocked.Where(a => a.Entry.TerritoryId == zone.RowId).ToList();
        var exact = matches.Count > 0;

        if (matches.Count == 0)
        {
            var groups = sheet
                .Where(r => r.Territory.RowId == zone.RowId && r.AethernetGroup != 0)
                .Select(r => r.AethernetGroup)
                .ToHashSet();
            matches = unlocked.Where(a => groups.Contains(a.Row.AethernetGroup)).ToList();
        }

        if (matches.Count == 0)
        {
            matches = unlocked
                .Where(a => a.Row.Territory.Value.PlaceNameRegion.RowId == zone.PlaceNameRegion.RowId)
                .OrderBy(a => a.Entry.GilCost)
                .Take(5)
                .ToList();
        }

        var list = matches
            .Select(a => new Destination(a.Entry.AetheryteId, a.Entry.SubIndex,
                a.Row.PlaceName.Value.Name.ToString(), a.Entry.GilCost))
            .ToList();
        return (list, exact);
    }

    private static unsafe void Teleport(Destination d, string friendName, uint friendWorld, string worldName)
    {
        if (Condition[ConditionFlag.InCombat] || Condition[ConditionFlag.BoundByDuty])
        {
            Chat.PrintError("[Friend Teleport] You can't teleport in combat or in a duty.");
            return;
        }

        if (!Telepo.Instance()->Teleport(d.Id, d.SubIndex))
        {
            Chat.PrintError($"[Friend Teleport] Teleport to {d.Name} failed.");
            return;
        }

        var myWorld = Objects.LocalPlayer?.CurrentWorld.RowId;
        if (friendWorld != 0 && myWorld != friendWorld)
            Chat.Print($"[Friend Teleport] {friendName} is on {worldName}, so you'll need to world visit to meet them.");
    }
}
