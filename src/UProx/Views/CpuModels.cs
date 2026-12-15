using System.Text.Json;
using UProx.Core;
using UProx.Services;

namespace UProx.Views;

/// <summary>
/// QEMU CPU models for VMs, as in qemu-server (PVE/QemuServer/CPUConfig.pm). The live list comes from
/// GET /nodes/{node}/capabilities/qemu/cpu (Proxmox VE 8+), which also has custom models; the built-in
/// list is the fallback for older servers.
/// </summary>
public static class CpuModels
{
    public const string Default = "x86-64-v2-AES";

    private static readonly string[] Recommended = { "x86-64-v2-AES", "x86-64-v3", "x86-64-v4", "x86-64-v2", "host", "max" };
    private static readonly string[] Generic = { "kvm64", "qemu64", "kvm32", "qemu32" };

    private static readonly string[] Intel =
    {
        "486", "pentium", "pentium2", "pentium3", "coreduo", "core2duo", "Conroe", "Penryn", "Nehalem", "Nehalem-IBRS",
        "Westmere", "Westmere-IBRS", "SandyBridge", "SandyBridge-IBRS", "IvyBridge", "IvyBridge-IBRS",
        "Haswell", "Haswell-IBRS", "Haswell-noTSX", "Haswell-noTSX-IBRS", "Broadwell", "Broadwell-IBRS", "Broadwell-noTSX", "Broadwell-noTSX-IBRS",
        "Skylake-Client", "Skylake-Client-IBRS", "Skylake-Client-noTSX-IBRS", "Skylake-Client-v4",
        "Skylake-Server", "Skylake-Server-IBRS", "Skylake-Server-noTSX-IBRS", "Skylake-Server-v4", "Skylake-Server-v5",
        "Cascadelake-Server", "Cascadelake-Server-v2", "Cascadelake-Server-noTSX", "Cascadelake-Server-v4", "Cascadelake-Server-v5",
        "Cooperlake", "Cooperlake-v2", "KnightsMill",
        "Icelake-Server", "Icelake-Server-noTSX", "Icelake-Server-v3", "Icelake-Server-v4", "Icelake-Server-v5", "Icelake-Server-v6", "Icelake-Server-v7",
        "SapphireRapids", "SapphireRapids-v2", "SapphireRapids-v3", "SapphireRapids-v4",
        "GraniteRapids", "GraniteRapids-v2", "GraniteRapids-v3", "SierraForest", "SierraForest-v2", "SierraForest-v3", "ClearwaterForest",
    };

    private static readonly string[] Amd =
    {
        "athlon", "phenom", "Opteron_G1", "Opteron_G2", "Opteron_G3", "Opteron_G4", "Opteron_G5",
        "EPYC", "EPYC-IBPB", "EPYC-v3", "EPYC-v4", "EPYC-v5", "EPYC-Rome", "EPYC-Rome-v2", "EPYC-Rome-v3", "EPYC-Rome-v4", "EPYC-Rome-v5",
        "EPYC-Milan", "EPYC-Milan-v2", "EPYC-Milan-v3", "EPYC-Genoa", "EPYC-Genoa-v2", "EPYC-Turin",
    };

    private static readonly Dictionary<string, (string Ru, string En)> Notes = new()
    {
        ["x86-64-v2-AES"] = ("по умолчанию: Intel с Westmere, AMD с Opteron G4", "default: Intel Westmere+, AMD Opteron G4+"),
        ["x86-64-v2"] = ("Intel с Nehalem, AMD с Opteron G3", "Intel Nehalem+, AMD Opteron G3+"),
        ["x86-64-v3"] = ("AVX2: Intel с Haswell, AMD с EPYC", "AVX2: Intel Haswell+, AMD EPYC+"),
        ["x86-64-v4"] = ("AVX-512: Intel с Skylake-SP, AMD с EPYC Genoa", "AVX-512: Intel Skylake-SP+, AMD EPYC Genoa+"),
        ["host"] = ("как у процессора узла; мешает миграции", "same as the node CPU; hinders migration"),
        ["max"] = ("все возможности, которые умеет QEMU/KVM", "all features QEMU/KVM supports"),
    };

    private static string Describe(string name, string? vendor)
    {
        if (Notes.TryGetValue(name, out var n)) return $"{name} — {L.T(n.Ru, n.En)}";
        var v = vendor switch
        {
            "GenuineIntel" => "Intel",
            "AuthenticAMD" => "AMD",
            "ARM" => "ARM",
            _ => null,
        };
        return v is null ? name : $"{name} — {v}";
    }

    /// <summary>Built-in list in display order.</summary>
    public static List<Opt> Builtin()
    {
        var list = new List<Opt>();
        list.AddRange(Recommended.Select(n => new Opt(n, Describe(n, null))));
        list.AddRange(Generic.Select(n => new Opt(n, Describe(n, null))));
        list.AddRange(Intel.Select(n => new Opt(n, Describe(n, "GenuineIntel"))));
        list.AddRange(Amd.Select(n => new Opt(n, Describe(n, "AuthenticAMD"))));
        return list;
    }

    /// <summary>Models the node offers (built-in list when the server cannot tell).</summary>
    public static async Task<List<Opt>> LoadAsync(ProxmoxClient client, string node)
    {
        try
        {
            var rows = await client.GetAsync<List<JsonElement>>($"nodes/{Uri.EscapeDataString(node)}/capabilities/qemu/cpu");
            var server = rows?.Where(r => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("name", out _))
                .Select(r => (Name: r.GetProperty("name").GetString() ?? "",
                    Vendor: r.TryGetProperty("vendor", out var v) ? v.GetString() : null,
                    Custom: r.TryGetProperty("custom", out var c) && (c.ValueKind == JsonValueKind.True || (c.ValueKind == JsonValueKind.Number && c.GetInt32() == 1))))
                .Where(r => r.Name.Length > 0)
                .ToList();
            if (server is not { Count: > 0 }) return Builtin();

            static int Rank(string name, string? vendor, bool custom)
            {
                var i = Array.IndexOf(Recommended, name);
                if (i >= 0) return i;
                if (custom) return 50;
                if (Array.IndexOf(Generic, name) is var g and >= 0) return 100 + g;
                return vendor switch { "GenuineIntel" => 1000, "AuthenticAMD" => 2000, _ => 3000 };
            }
            var known = Intel.Concat(Amd).Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i);
            var list = server
                .OrderBy(r => Rank(r.Name, r.Vendor, r.Custom))
                .ThenBy(r => known.TryGetValue(r.Name, out var k) ? k : int.MaxValue)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .Select(r => new Opt(r.Name, r.Custom ? $"{r.Name} — {L.T("свой", "custom")}" : Describe(r.Name, r.Vendor)))
                .ToList();
            // x86-64-v* are built into qemu-server and may be missing from older capability lists.
            foreach (var n in Recommended.Reverse().Where(n => list.All(o => o.Value != n)))
                list.Insert(0, new Opt(n, Describe(n, null)));
            return list;
        }
        catch (Exception ex)
        {
            Log.Info("capabilities/qemu/cpu: " + ex.Message);
            return Builtin();
        }
    }

    /// <summary>The cputype part of a VM "cpu" option ("host" or "cputype=host,flags=+aes").</summary>
    public static string TypeOf(string? cpu)
    {
        if (string.IsNullOrWhiteSpace(cpu)) return "kvm64";
        foreach (var part in cpu.Split(','))
        {
            if (!part.Contains('=')) return part.Trim();
            if (part.StartsWith("cputype=", StringComparison.Ordinal)) return part["cputype=".Length..].Trim();
        }
        return "kvm64";
    }

    /// <summary>Replaces the type in a "cpu" option and keeps flags and other settings.</summary>
    public static string WithType(string? cpu, string type)
    {
        if (string.IsNullOrWhiteSpace(cpu)) return type;
        var rest = cpu.Split(',').Where(p => p.Contains('=') && !p.StartsWith("cputype=", StringComparison.Ordinal)).ToList();
        return string.Join(',', new[] { type }.Concat(rest));
    }
}
