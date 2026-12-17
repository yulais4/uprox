using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using UProx.Core;
using UProx.Core.Json;
using UProx.Helpers;
using UProx.Localization;

namespace UProx.Datacenter;

/// <summary>Helpers to read loosely-typed Proxmox JSON rows.</summary>
public static class J
{
    public static string S(JsonElement row, string key)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty(key, out var v)) return "";
        return v.ValueKind == JsonValueKind.Array
            ? string.Join(", ", v.EnumerateArray().Select(e => ProxmoxJson.ScalarToString(e) ?? ""))
            : ProxmoxJson.ScalarToString(v) ?? "";
    }

    public static bool Has(JsonElement row, string key) => S(row, key).Length > 0;

    public static bool B(JsonElement row, string key, bool def = false)
    {
        var s = S(row, key);
        return s.Length == 0 ? def : s is "1" or "true" or "yes" or "on";
    }

    public static double? D(JsonElement row, string key)
        => double.TryParse(S(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    public static long? Long(JsonElement row, string key) => D(row, key) is { } d ? (long)d : null;

    public static string YesNo(bool b) => b ? L.T("Да", "Yes") : L.T("Нет", "No");

    public static JsonElement Obj(params (string Key, object? Value)[] fields)
        => JsonSerializer.SerializeToElement(fields.Where(f => f.Value != null).ToDictionary(f => f.Key, f => f.Value));
}

/// <summary>Table column.</summary>
public sealed class Col
{
    public string Header { get; }
    /// <summary>&gt;0: pixels; &lt;=0: star weight (0 means 1*).</summary>
    public double Width { get; }
    public Func<JsonElement, string> Get { get; }

    public Col(string header, Func<JsonElement, string> get, double width = 0)
    {
        Header = header;
        Get = get;
        Width = width;
    }

    public static Col F(string header, string key, double width = 0) => new(header, r => J.S(r, key), width);

    public static Col Bool(string header, string key, double width = 90, bool def = false, bool invert = false)
        => new(header, r => J.YesNo(J.B(r, key, def) ^ invert), width);

    public static Col Time(string header, string key, double width = 160) => new(header, r => J.Long(r, key) is > 0 and var t ? Fmt.UnixTime(t) : "", width);

    public static Col Bytes(string header, string key, double width = 110) => new(header, r => J.D(r, key) is { } d ? Fmt.Bytes(d) : "", width);
}

public enum FieldKind
{
    Text,
    Password,
    Number,
    Bool,
    Combo,
    MultiLine,
}

/// <summary>Input field of a create/edit form.</summary>
public sealed class Field
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public FieldKind Kind { get; init; } = FieldKind.Text;
    public string? Default { get; init; }
    public string? Placeholder { get; init; }
    public bool Required { get; init; }
    /// <summary>Shown only when creating (e.g. IDs and passwords).</summary>
    public bool CreateOnly { get; init; }
    /// <summary>Combo options: (value, text).</summary>
    public IReadOnlyList<(string Value, string Text)>? Options { get; init; }
    /// <summary>Loads combo options on dialog open.</summary>
    public Func<ProxmoxClient, Task<IReadOnlyList<(string Value, string Text)>>>? LoadOptions { get; init; }
    /// <summary>Combo accepts free text.</summary>
    public bool Editable { get; init; }
}

/// <summary>Values entered in a form.</summary>
public sealed class FormResult
{
    /// <summary>All non-empty values.</summary>
    public Dictionary<string, string> Values { get; } = new();
    /// <summary>Values that differ from the edited row.</summary>
    public Dictionary<string, string> Changed { get; } = new();
    /// <summary>Keys that were cleared while editing (to send as "delete").</summary>
    public List<string> Cleared { get; } = new();

    public string this[string key] => Values.TryGetValue(key, out var v) ? v : "";

    public IEnumerable<KeyValuePair<string, string>> Pairs(IEnumerable<string>? except = null)
    {
        var skip = except?.ToHashSet() ?? new HashSet<string>();
        return Values.Where(kv => !skip.Contains(kv.Key));
    }

    /// <summary>Changed values plus "delete=a,b" for cleared ones.</summary>
    public List<KeyValuePair<string, string>> UpdatePairs(IEnumerable<string>? except = null)
    {
        var skip = except?.ToHashSet() ?? new HashSet<string>();
        var list = Changed.Where(kv => !skip.Contains(kv.Key)).ToList();
        var cleared = Cleared.Where(k => !skip.Contains(k)).ToList();
        if (cleared.Count > 0) list.Add(new("delete", string.Join(',', cleared)));
        return list;
    }
}

public sealed class FormContext
{
    public required ProxmoxClient Client { get; init; }
    public required FormResult Form { get; init; }
    public JsonElement? Row { get; init; }
    public required IReadOnlyList<JsonElement> Rows { get; init; }
    public required XamlRoot XamlRoot { get; init; }
    /// <summary>Runs after the form closes (only one dialog can be open at a time).</summary>
    public Func<Task>? ThenShow { get; set; }
}

public sealed class FormSpec
{
    public string Title { get; init; } = "";
    /// <summary>Label of the add-menu item when a table has several create forms.</summary>
    public string? MenuText { get; init; }
    public List<Field> Fields { get; init; } = new();
    public required Func<FormContext, Task> Submit { get; init; }
}

public sealed class RowContext
{
    public required ProxmoxClient Client { get; init; }
    public JsonElement Row { get; init; }
    public required IReadOnlyList<JsonElement> Rows { get; init; }
    public required XamlRoot XamlRoot { get; init; }
}

/// <summary>Custom toolbar button.</summary>
public sealed class TableAction
{
    public string Text { get; init; } = "";
    public string Glyph { get; init; } = "";
    /// <summary>When false the button is enabled without a selected row.</summary>
    public bool NeedsRow { get; init; } = true;
    public Func<JsonElement, bool>? IsEnabled { get; init; }
    public Func<JsonElement, string>? DynamicText { get; init; }
    public required Func<RowContext, Task> Run { get; init; }
}

public sealed class TableData
{
    public List<JsonElement> Rows { get; init; } = new();
    public string? Info { get; init; }
}

/// <summary>Declarative description of a datacenter table view.</summary>
public sealed class TableSpec
{
    public required Func<ProxmoxClient, Task<TableData>> Load { get; init; }
    public List<Col> Columns { get; init; } = new();
    public string? Info { get; init; }
    public List<FormSpec> Create { get; init; } = new();
    public Func<JsonElement, FormSpec>? Edit { get; init; }
    public Func<RowContext, Task>? Delete { get; init; }
    public Func<JsonElement, string>? RowName { get; init; }
    public List<TableAction> Actions { get; init; } = new();
    /// <summary>Double-click runs this (e.g. shows a task log); takes precedence over <see cref="OpenResource"/> and Edit.</summary>
    public Func<RowContext, Task>? Open { get; init; }
    /// <summary>Double-click opens this resource in the tree (e.g. "qemu/100").</summary>
    public Func<JsonElement, string?>? OpenResource { get; init; }
    public string? EmptyText { get; init; }
    /// <summary>Friendly text instead of an API error (e.g. "Ceph is not installed").</summary>
    public Func<ProxmoxApiException, string?>? MapError { get; init; }

    public static Func<ProxmoxClient, Task<TableData>> ListOf(string path, Func<JsonElement, IEnumerable<JsonElement>>? flatten = null,
        Func<JsonElement, object?>? orderBy = null)
        => async client =>
        {
            var rows = await client.GetAsync<List<JsonElement>>(path) ?? new List<JsonElement>();
            IEnumerable<JsonElement> result = flatten is null ? rows : rows.SelectMany(flatten);
            if (orderBy != null) result = result.OrderBy(orderBy);
            return new TableData { Rows = result.ToList() };
        };

    public static Func<RowContext, Task> DeleteAt(Func<JsonElement, string> path)
        => async ctx => await ctx.Client.DeleteAsync(path(ctx.Row));

    public static string Seg(string s) => Uri.EscapeDataString(s);
}

/// <summary>Key/value options object (e.g. /cluster/options) with per-key editing.</summary>
public sealed class OptionsSpec
{
    public required string Path { get; init; }
    public Dictionary<string, string> Labels { get; init; } = new();
    /// <summary>Keys that are hidden (shown elsewhere or internal).</summary>
    public HashSet<string> Hidden { get; init; } = new() { "digest" };
    /// <summary>Keys always listed even when unset.</summary>
    public List<string> Known { get; init; } = new();
    public Dictionary<string, (string Value, string Text)[]> Choices { get; init; } = new();
    public bool ReadOnly { get; init; }
    public string? Info { get; init; }
    public List<TableAction> Actions { get; init; } = new();
}
