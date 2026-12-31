using UProx.Core.Models;

namespace UProx.Services;

/// <summary>
/// Folders of VMs and containers in the tree of the current server. They exist in UProx only (settings.json);
/// Proxmox VE knows nothing about them. A guest is in one folder at most; Favorites is an extra list:
/// a favorite also stays in its folder or under its node. Folders can be nested. Guests are kept by VMID, which is unique in a cluster
/// and survives a migration to another node.
/// </summary>
public static class GuestFolders
{
    private const string Prefix = "folder/";
    public const string FavoritesId = Prefix + "favorites";

    /// <summary>Raised on the UI thread when a folder or its guests change (not when it is opened or closed).</summary>
    public static event EventHandler? Changed;

    private static readonly HashSet<int> Leaving = new();
    private static ServerProfile? _leavingProfile;

    private static ServerProfile? Profile => Session.Current?.Profile;

    private static GuestFolder? Find(string? id)
        => id is null ? null : Profile?.Folders.FirstOrDefault(f => Prefix + f.Id == id);

    private static List<int>? GuestsOf(string? id) => id == FavoritesId ? Profile?.Favorites : Find(id)?.Guests;

    public static bool IsFolder(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    public static bool Exists(string id) => GuestsOf(id) != null;

    /// <summary>Id of the folder this one is in, or null at the top.</summary>
    public static string? ParentOf(string? id)
        => Find(id)?.ParentId is { } parent && Find(Prefix + parent) != null ? Prefix + parent : null;

    /// <summary>The user's folders right inside a folder (null: at the top), by name.</summary>
    public static List<string> ChildrenOf(string? id)
        => (Profile?.Folders ?? new()).Where(f => ParentOf(Prefix + f.Id) == id)
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => Prefix + f.Id).ToList();

    /// <summary>All the user's folders in tree order, or those inside a folder at any depth.</summary>
    public static IEnumerable<string> Descendants(string? id = null)
        => ChildrenOf(id).SelectMany(c => Descendants(c).Prepend(c));

    /// <summary>True when the folder itself or a folder inside it holds the guest.</summary>
    public static bool ContainsDeep(string id, int? vmid) => Contains(id, vmid) || Descendants(id).Any(c => Contains(c, vmid));

    /// <summary>"Outer / Inner" for menus, where the tree is not visible.</summary>
    public static string PathOf(string id) => ParentOf(id) is { } parent ? PathOf(parent) + " / " + NameOf(id) : NameOf(id);

    public static string NameOf(string? id) => id == FavoritesId ? L.T("Избранное", "Favorites") : Find(id)?.Name ?? "";

    public static string GlyphOf(string? id) => id == FavoritesId ? "\uE735" : "\uE8B7";

    public static bool Contains(string id, int? vmid) => vmid is { } v && GuestsOf(id)?.Contains(v) == true;

    /// <summary>The user's folder (never Favorites) the guest is in, or null.</summary>
    public static string? FolderOf(int? vmid)
        => vmid is { } v && Profile?.Folders.FirstOrDefault(f => f.Guests.Contains(v)) is { } folder ? Prefix + folder.Id : null;

    /// <summary>True when another folder at the same place already has this name.</summary>
    public static bool NameTaken(string name, string? parentId, string? exceptId)
        => (parentId is null ? ChildrenOf(null).Prepend(FavoritesId) : ChildrenOf(parentId))
            .Any(id => id != exceptId && string.Equals(NameOf(id), name, StringComparison.CurrentCultureIgnoreCase));

    public static string? Create(string name, string? parentId)
    {
        if (Profile is not { } p) return null;
        var folder = new GuestFolder { Name = name, ParentId = Find(parentId)?.Id };
        p.Folders.Add(folder);
        Save();
        return Prefix + folder.Id;
    }

    public static void Rename(string id, string name)
    {
        if (Find(id) is not { } folder) return;
        folder.Name = name;
        Save();
    }

    /// <summary>
    /// Removes the folder. What it held moves one level up: to the outer folder, or, from a top folder,
    /// the guests back under their nodes.
    /// </summary>
    public static void Delete(string id)
    {
        if (Find(id) is not { } folder) return;
        var parent = Find(ParentOf(id));
        foreach (var child in ChildrenOf(id)) Find(child)!.ParentId = parent?.Id;
        parent?.Guests.AddRange(folder.Guests);
        Profile!.Folders.Remove(folder);
        Save();
    }

    /// <summary>A folder can go anywhere except into itself, a folder inside it, or where it already is.</summary>
    public static bool CanMove(string id, string? parentId)
        => Find(id) != null && parentId != FavoritesId && parentId != id && parentId != ParentOf(id)
           && (parentId is null || !Descendants(id).Contains(parentId));

    /// <summary>Puts a folder inside another one, or at the top (null).</summary>
    public static void Move(string id, string? parentId)
    {
        if (!CanMove(id, parentId)) return;
        Find(id)!.ParentId = Find(parentId)?.Id;
        Save();
    }

    /// <summary>Puts the guest in the folder, taking it out of the one it was in.</summary>
    public static void Add(string id, int vmid)
    {
        if (GuestsOf(id) is not { } guests) return;
        if (id != FavoritesId) TakeOut(vmid);
        if (!guests.Contains(vmid)) guests.Add(vmid);
        Save();
    }

    public static void Remove(string id, int vmid)
    {
        if (GuestsOf(id)?.Remove(vmid) == true) Save();
    }

    /// <summary>Applies a selection made among the <paramref name="listed"/> guests; others in the folder stay.</summary>
    public static void SetGuests(string id, IReadOnlyCollection<int> listed, IReadOnlyCollection<int> selected)
    {
        if (GuestsOf(id) is not { } guests) return;
        guests.RemoveAll(listed.Contains);
        foreach (var vmid in selected)
        {
            if (id != FavoritesId) TakeOut(vmid);
            guests.Add(vmid);
        }
        Save();
    }

    private static void TakeOut(int vmid)
    {
        foreach (var f in Profile!.Folders) f.Guests.Remove(vmid);
    }

    public static bool IsCollapsed(string id) => id == FavoritesId ? Profile?.FavoritesCollapsed == true : Find(id)?.Collapsed == true;

    public static void SetCollapsed(string id, bool collapsed)
    {
        if (IsCollapsed(id) == collapsed || Profile is not { } p) return;
        if (id == FavoritesId) p.FavoritesCollapsed = collapsed;
        else if (Find(id) is { } folder) folder.Collapsed = collapsed;
        SettingsService.Save();
    }

    /// <summary>
    /// The guest is being deleted: once it is gone, forget it. Proxmox gives its VMID to the next new guest,
    /// which must not turn up in the old one's folder.
    /// </summary>
    public static void ForgetWhenGone(int vmid)
    {
        if (!ReferenceEquals(_leavingProfile, Profile)) Leaving.Clear();
        _leavingProfile = Profile;
        Leaving.Add(vmid);
    }

    /// <summary>Called with every new resource list, before the tree is built from it.</summary>
    public static void ForgetGone(IReadOnlyList<ClusterResource> resources)
    {
        if (Leaving.Count == 0 || Profile is not { } p || !ReferenceEquals(p, _leavingProfile)) return;
        var gone = Leaving.Where(v => resources.All(r => r.VmId != v)).ToList();
        if (gone.Count == 0) return;
        foreach (var vmid in gone)
        {
            Leaving.Remove(vmid);
            TakeOut(vmid);
            p.Favorites.Remove(vmid);
        }
        SettingsService.Save();
    }

    private static void Save()
    {
        SettingsService.Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
