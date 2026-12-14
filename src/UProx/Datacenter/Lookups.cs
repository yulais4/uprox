using System.Text.Json;
using UProx.Core;
using UProx.Core.Models;
using UProx.Localization;
using UProx.Services;

namespace UProx.Datacenter;

/// <summary>Option lists for combo boxes in forms.</summary>
public static class Lookups
{
    private static IReadOnlyList<ClusterResource> Res => Session.Current?.Resources ?? Array.Empty<ClusterResource>();

    public static Task<IReadOnlyList<(string, string)>> Nodes(ProxmoxClient _)
        => Task.FromResult<IReadOnlyList<(string, string)>>(Res.Where(r => r.Type == "node").Select(r => (r.Node!, r.Node!)).OrderBy(x => x.Item1).ToList());

    public static Task<IReadOnlyList<(string, string)>> Guests(ProxmoxClient _)
        => Task.FromResult<IReadOnlyList<(string, string)>>(Res.Where(r => r.IsGuest).OrderBy(r => r.VmId)
            .Select(r => ($"{r.VmId}", $"{r.VmId} ({r.Name}) — {(r.Type == "qemu" ? "VM" : "CT")}")).ToList());

    /// <summary>HA resource IDs: vm:100 / ct:200.</summary>
    public static Task<IReadOnlyList<(string, string)>> HaSids(ProxmoxClient _)
        => Task.FromResult<IReadOnlyList<(string, string)>>(Res.Where(r => r.IsGuest).OrderBy(r => r.VmId)
            .Select(r => ($"{(r.Type == "qemu" ? "vm" : "ct")}:{r.VmId}", $"{(r.Type == "qemu" ? "vm" : "ct")}:{r.VmId} ({r.Name})")).ToList());

    public static Func<ProxmoxClient, Task<IReadOnlyList<(string, string)>>> Storages(string content)
        => async client =>
        {
            var list = await client.GetAsync<List<JsonElement>>("storage");
            return list.Where(s => J.S(s, "content").Split(',').Contains(content) && !J.B(s, "disable"))
                .Select(s => (J.S(s, "storage"), J.S(s, "storage"))).OrderBy(x => x.Item1).ToList();
        };

    public static async Task<IReadOnlyList<(string, string)>> Roles(ProxmoxClient client)
        => (await client.GetAsync<List<JsonElement>>("access/roles")).Select(r => (J.S(r, "roleid"), J.S(r, "roleid"))).OrderBy(x => x.Item1).ToList();

    public static async Task<IReadOnlyList<(string, string)>> Users(ProxmoxClient client)
        => (await client.GetAsync<List<JsonElement>>("access/users")).Select(r => (J.S(r, "userid"), J.S(r, "userid"))).OrderBy(x => x.Item1).ToList();

    public static async Task<IReadOnlyList<(string, string)>> Groups(ProxmoxClient client)
        => (await client.GetAsync<List<JsonElement>>("access/groups")).Select(r => (J.S(r, "groupid"), J.S(r, "groupid"))).OrderBy(x => x.Item1).ToList();

    public static async Task<IReadOnlyList<(string, string)>> Realms(ProxmoxClient client)
        => (await client.GetAsync<List<JsonElement>>("access/domains")).Select(r => (J.S(r, "realm"), J.S(r, "realm"))).ToList();

    public static async Task<IReadOnlyList<(string, string)>> Zones(ProxmoxClient client)
        => (await client.GetAsync<List<JsonElement>>("cluster/sdn/zones")).Select(r => (J.S(r, "zone"), J.S(r, "zone"))).ToList();

    public static IReadOnlyList<(string, string)> Pairs(params string[] values) => values.Select(v => (v, v)).ToList();

    public static IReadOnlyList<(string, string)> YesNoAny => new[] { ("1", L.T("Да", "Yes")), ("0", L.T("Нет", "No")) };
}
