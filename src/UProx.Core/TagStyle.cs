using System.Globalization;

namespace UProx.Core;

/// <summary>RGB colour, 0..255 per channel.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string Hex => $"{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? hex, out Rgb rgb)
    {
        rgb = default;
        hex = hex?.Trim().TrimStart('#');
        if (hex is not { Length: 6 } || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        rgb = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }
}

/// <summary>
/// Tag colours and display options as in the Proxmox VE web UI (7.3+): datacenter.cfg "tag-style"
/// (color-map, shape, ordering, case-sensitive) plus the automatic colour derived from the tag text.
/// </summary>
public sealed class TagStyle
{
    public static readonly string[] Shapes = { "circle", "dense", "full", "none" };

    /// <summary>Per-tag override: background and optional text colour.</summary>
    public Dictionary<string, (Rgb Bg, Rgb? Fg)> ColorMap { get; } = new(StringComparer.Ordinal);

    /// <summary>Tree display: circle (default), dense, full or none.</summary>
    public string Shape { get; set; } = "circle";

    /// <summary>"alphabetical" (default) or "config".</summary>
    public string Ordering { get; set; } = "alphabetical";

    public bool CaseSensitive { get; set; }

    public static TagStyle Default { get; } = new();

    /// <summary>Parses the datacenter.cfg property string, e.g. "color-map=prod:FF0000:FFFFFF;web:00AA00,shape=full".</summary>
    public static TagStyle Parse(string? value)
    {
        var style = new TagStyle();
        if (string.IsNullOrWhiteSpace(value)) return style;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].Trim();
            var val = part[(eq + 1)..].Trim();
            switch (key)
            {
                case "shape":
                    if (Shapes.Contains(val)) style.Shape = val;
                    break;
                case "ordering":
                    style.Ordering = val == "config" ? "config" : "alphabetical";
                    break;
                case "case-sensitive":
                    style.CaseSensitive = val is "1" or "true" or "yes" or "on";
                    break;
                case "color-map":
                    foreach (var entry in val.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        // tag:bg[:fg]; some documentation writes tag=bg, accept both.
                        var bits = entry.Split(':', '=');
                        if (bits.Length < 2 || bits[0].Length == 0 || !Rgb.TryParse(bits[1], out var bg)) continue;
                        Rgb? fg = bits.Length > 2 && Rgb.TryParse(bits[2], out var f) ? f : null;
                        style.ColorMap[bits[0]] = (bg, fg);
                    }
                    break;
            }
        }
        return style;
    }

    /// <summary>Property string for PUT /cluster/options tag-style; empty when everything is default.</summary>
    public string Format()
    {
        var parts = new List<string>();
        if (CaseSensitive) parts.Add("case-sensitive=1");
        if (ColorMap.Count > 0)
            parts.Add("color-map=" + string.Join(';', ColorMap.Select(kv => $"{kv.Key}:{kv.Value.Bg.Hex}" + (kv.Value.Fg is { } fg ? ":" + fg.Hex : ""))));
        if (Ordering != "alphabetical") parts.Add("ordering=" + Ordering);
        if (Shape != "circle") parts.Add("shape=" + Shape);
        return string.Join(',', parts);
    }

    /// <summary>Tags of a guest ("a;b", "a,b" or "a b") in display order.</summary>
    public IReadOnlyList<string> Split(string? tags)
    {
        var list = (tags ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (Ordering != "config")
        {
            list.Sort((a, b) =>
            {
                var c = string.Compare(a.ToLowerInvariant(), b.ToLowerInvariant(), StringComparison.Ordinal);
                return c != 0 ? c : string.Compare(a, b, StringComparison.CurrentCulture);
            });
        }
        return list;
    }

    /// <summary>Background and text colour of a tag.</summary>
    public (Rgb Bg, Rgb Fg) ColorsFor(string tag)
    {
        if (ColorMap.TryGetValue(tag, out var o) || (!CaseSensitive && TryFindIgnoreCase(tag, out o)))
            return (o.Bg, o.Fg ?? TextFor(o.Bg));
        var bg = AutoColor(tag);
        return (bg, TextFor(bg));
    }

    private bool TryFindIgnoreCase(string tag, out (Rgb Bg, Rgb? Fg) value)
    {
        foreach (var kv in ColorMap)
        {
            if (string.Equals(kv.Key, tag, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>Port of Proxmox.Utils.stringToRGB: a hash of the text, blended 70 % over white.</summary>
    public static Rgb AutoColor(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return new Rgb(0, 0, 0);
        var s = tag + "prox"; // give short strings more variance
        var hash = 0;
        unchecked
        {
            foreach (var ch in s) hash = ch + ((hash << 5) - hash);
        }
        static byte Mix(int c) => (byte)Math.Round(c * 0.7 + 255 * 0.3, MidpointRounding.AwayFromZero);
        return new Rgb(Mix(hash & 255), Mix((hash >> 8) & 255), Mix((hash >> 16) & 255));
    }

    /// <summary>Port of Proxmox.Utils.getTextContrastClass (simplified SAPC): white or black text.</summary>
    public static Rgb TextFor(Rgb bg)
    {
        const double blkThrs = 0.022, blkClmp = 1.414;
        double r = Math.Pow(bg.R / 255.0, 2.4), g = Math.Pow(bg.G / 255.0, 2.4), b = Math.Pow(bg.B / 255.0, 2.4);
        var y = r * 0.2126729 + g * 0.7151522 + b * 0.072175;
        y = y > blkThrs ? y : y + Math.Pow(blkThrs - y, blkClmp);
        var contrastLight = Math.Pow(y, 0.65) - 1;
        var contrastDark = Math.Pow(y, 0.56) - 0.046134502;
        return Math.Abs(contrastLight) >= Math.Abs(contrastDark) ? new Rgb(255, 255, 255) : new Rgb(0, 0, 0);
    }

    /// <summary>Tag colours exist in the web UI since Proxmox VE 7.3.</summary>
    public static bool SupportedBy(string? pveVersion)
    {
        if (string.IsNullOrEmpty(pveVersion)) return true;
        var bits = pveVersion.Split('.', '-');
        if (!int.TryParse(bits[0], out var major)) return true;
        var minor = bits.Length > 1 && int.TryParse(bits[1], out var m) ? m : 0;
        return major > 7 || (major == 7 && minor >= 3);
    }
}
