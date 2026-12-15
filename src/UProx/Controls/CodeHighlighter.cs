using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace UProx.Controls;

/// <summary>
/// Small regex-based syntax highlighter for fenced code blocks in notes (```bash, ```python ...).
/// It colours comments, strings, numbers, keywords, variables and the like; anything it does not
/// recognise stays plain. Colours follow VS Code's Light+/Dark+ themes.
/// </summary>
public static class CodeHighlighter
{
    private enum Kind { Plain, Comment, String, Number, Keyword, Control, Constant, Builtin, Function, Variable, Key, Added, Removed, Meta }

    private sealed record Language(string Name, Regex Pattern, HashSet<string> Keywords, HashSet<string> Control, HashSet<string> Constants, HashSet<string> Builtins);

    private static HashSet<string> Set(string words, bool ignoreCase = false) =>
        new(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private const RegexOptions Opts = RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private const string Num = @"(?<number>\b(?:0[xX][0-9a-fA-F_]+|0[bB][01_]+|\d[\d_]*(?:\.\d+)?(?:[eE][+-]?\d+)?)\b)";
    private const string Word = @"(?<word>\b[A-Za-z_][\w]*\b)";

    private static readonly Language Bash = new("bash",
        new Regex(@"(?<comment>(?<![^\s;|&(])#.*$)|(?<string>""(?:\\.|[^""\\])*""?|'[^']*'?)|(?<variable>\$\{[^}\n]*\}?|\$\(|\$[A-Za-z_]\w*|\$[@#?*!$0-9-])|" + Num + @"|(?<word>\b[A-Za-z_][\w.-]*\b)", Opts),
        Set("function in select time coproc"),
        Set("if then else elif fi for while until do done case esac return exit break continue"),
        Set("true false"),
        Set("echo printf cd pwd ls cat grep egrep sed awk cut sort uniq head tail wc tee xargs find chmod chown mkdir rm cp mv ln touch tar gzip zstd curl wget ssh scp rsync " +
            "sudo su apt apt-get dpkg systemctl journalctl service mount umount df du free ps kill killall top ip ping dig " +
            "export local readonly declare unset source alias read shift set test eval exec trap " +
            "qm pct pvesm pvecm pveam pvesh pveversion pveceph vzdump qmrestore pct zfs zpool lvs vgs pvs lvcreate"));

    private static readonly Language Python = new("python",
        new Regex(@"(?<comment>#.*$)|(?<string>(?:[rRbBuUfF]{1,2})?(?:""""""[\s\S]*?(?:""""""|\z)|'''[\s\S]*?(?:'''|\z)|""(?:\\.|[^""\\\n])*""?|'(?:\\.|[^'\\\n])*'?))|(?<meta>@[A-Za-z_][\w.]*)|" + Num + "|" + Word, Opts),
        Set("def class lambda global nonlocal import from as with async await del pass yield is not and or in"),
        Set("if elif else for while try except finally raise return break continue match case"),
        Set("True False None self cls"),
        Set("print len range open int str float bool list dict set tuple type isinstance enumerate zip map filter sorted sum min max abs any all input super object Exception ValueError KeyError"));

    private static readonly Language Js = new("javascript",
        new Regex(@"(?<comment>//.*$|/\*[\s\S]*?(?:\*/|\z))|(?<string>""(?:\\.|[^""\\\n])*""?|'(?:\\.|[^'\\\n])*'?|`(?:\\.|[^`\\])*`?)|" + Num + @"|(?<word>\b[A-Za-z_$][\w$]*\b)", Opts),
        Set("var let const function class extends new this super typeof instanceof in of delete void async await yield import export from default static get set interface type enum implements as"),
        Set("if else for while do switch case break continue return try catch finally throw"),
        Set("true false null undefined NaN Infinity"),
        Set("console window document Math JSON Object Array String Number Boolean Promise Map Set Date RegExp Error fetch require module process"));

    private static readonly Language Json = new("json",
        new Regex(@"(?<key>""(?:\\.|[^""\\])*""(?=\s*:))|(?<string>""(?:\\.|[^""\\])*""?)|(?<number>-?\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b)|" + Word, Opts),
        Set(""), Set(""), Set("true false null"), Set(""));

    private static readonly Language Yaml = new("yaml",
        new Regex(@"(?<comment>(?<!\S)#.*$)|(?<key>^[ \t-]*[\w.""'/-]+(?=\s*:(?:\s|$)))|(?<string>""(?:\\.|[^""\\])*""?|'[^']*'?)|" + Num + "|" + Word, Opts),
        Set(""), Set(""), Set("true false yes no on off null"), Set(""));

    private static readonly Language PowerShell = new("powershell",
        new Regex(@"(?<comment>#.*$|<#[\s\S]*?(?:#>|\z))|(?<string>""(?:`.|[^""`])*""?|'[^']*'?)|(?<variable>\$\{[^}]*\}|\$[\w:]+)|(?<function>\b[A-Z][a-z]+-[A-Z]\w*\b)|(?<meta>(?<=\s)-[A-Za-z]\w*)|" + Num + "|" + Word, Opts | RegexOptions.IgnoreCase),
        Set("function param begin process end filter class enum using", true),
        Set("if elseif else for foreach while do until switch break continue return try catch finally throw trap exit", true),
        Set("$true $false $null", true),
        Set(""));

    private static readonly Language Diff = new("diff",
        new Regex(@"(?<meta>^(?:@@.*|diff .*|index .*|\+\+\+ .*|--- .*))$|(?<added>^\+.*$)|(?<removed>^-.*$)", Opts),
        Set(""), Set(""), Set(""), Set(""));

    private static readonly Dictionary<string, Language> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bash"] = Bash, ["sh"] = Bash, ["shell"] = Bash, ["zsh"] = Bash, ["console"] = Bash, ["shellscript"] = Bash,
        ["python"] = Python, ["py"] = Python, ["python3"] = Python,
        ["javascript"] = Js, ["js"] = Js, ["jsx"] = Js, ["typescript"] = Js, ["ts"] = Js, ["tsx"] = Js, ["node"] = Js,
        ["json"] = Json, ["jsonc"] = Json,
        ["yaml"] = Yaml, ["yml"] = Yaml,
        ["powershell"] = PowerShell, ["ps1"] = PowerShell, ["pwsh"] = PowerShell, ["ps"] = PowerShell,
        ["diff"] = Diff, ["patch"] = Diff,
    };

    /// <summary>True if <paramref name="language"/> (the word after ```) is one we colour.</summary>
    public static bool Supports(string? language) => language != null && ByName.ContainsKey(language);

    /// <summary>Adds the code to <paramref name="target"/> as coloured runs (plain if the language is unknown).</summary>
    public static void Fill(InlineCollection target, string code, string? language)
    {
        if (language is null || !ByName.TryGetValue(language, out var lang))
        {
            target.Add(new Run { Text = code });
            return;
        }
        var colors = IsDark() ? Dark : Light;
        var pos = 0;
        foreach (Match m in lang.Pattern.Matches(code))
        {
            if (m.Length == 0) continue;
            if (m.Index > pos) target.Add(new Run { Text = code[pos..m.Index] });
            var kind = Classify(lang, m, code);
            var run = new Run { Text = m.Value };
            if (kind != Kind.Plain && colors.TryGetValue(kind, out var brush)) run.Foreground = brush;
            if (kind == Kind.Comment) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
            target.Add(run);
            pos = m.Index + m.Length;
        }
        if (pos < code.Length) target.Add(new Run { Text = code[pos..] });
    }

    private static Kind Classify(Language lang, Match m, string code)
    {
        if (m.Groups["comment"].Success) return Kind.Comment;
        if (m.Groups["key"].Success) return Kind.Key;
        if (m.Groups["string"].Success) return Kind.String;
        if (m.Groups["variable"].Success) return lang == PowerShell && lang.Constants.Contains(m.Value) ? Kind.Constant : Kind.Variable;
        if (m.Groups["number"].Success) return Kind.Number;
        if (m.Groups["function"].Success) return Kind.Function;
        if (m.Groups["added"].Success) return Kind.Added;
        if (m.Groups["removed"].Success) return Kind.Removed;
        if (m.Groups["meta"].Success) return Kind.Meta;
        if (m.Groups["word"].Success)
        {
            var w = m.Value;
            if (lang.Control.Contains(w)) return Kind.Control;
            if (lang.Keywords.Contains(w)) return Kind.Keyword;
            if (lang.Constants.Contains(w)) return Kind.Constant;
            if (lang.Builtins.Contains(w)) return Kind.Builtin;
            // Python/JS: the name right after def/class/function is a function or type name.
            if (PrecededBy(code, m.Index, "def ", "class ", "function ")) return Kind.Function;
        }
        return Kind.Plain;
    }

    private static bool PrecededBy(string code, int index, params string[] words) =>
        words.Any(w => index >= w.Length && string.CompareOrdinal(code, index - w.Length, w, 0, w.Length) == 0);

    /// <summary>Colour of `inline code` (the string colour of the current theme).</summary>
    public static Brush InlineCodeBrush() => IsDark() ? Dark[Kind.String] : Light[Kind.String];

    private static bool IsDark() => Helpers.ThemeState.IsDark;

    private static SolidColorBrush B(uint rgb) => new(Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private static readonly Dictionary<Kind, SolidColorBrush> Light = new()
    {
        [Kind.Comment] = B(0x008000), [Kind.String] = B(0xA31515), [Kind.Number] = B(0x098658),
        [Kind.Keyword] = B(0x0000FF), [Kind.Control] = B(0xAF00DB), [Kind.Constant] = B(0x0000FF),
        [Kind.Builtin] = B(0x267F99), [Kind.Function] = B(0x795E26), [Kind.Variable] = B(0x001080),
        [Kind.Key] = B(0x0451A5), [Kind.Added] = B(0x098658), [Kind.Removed] = B(0xA31515), [Kind.Meta] = B(0x795E26),
    };

    private static readonly Dictionary<Kind, SolidColorBrush> Dark = new()
    {
        [Kind.Comment] = B(0x6A9955), [Kind.String] = B(0xCE9178), [Kind.Number] = B(0xB5CEA8),
        [Kind.Keyword] = B(0x569CD6), [Kind.Control] = B(0xC586C0), [Kind.Constant] = B(0x569CD6),
        [Kind.Builtin] = B(0x4EC9B0), [Kind.Function] = B(0xDCDCAA), [Kind.Variable] = B(0x9CDCFE),
        [Kind.Key] = B(0x9CDCFE), [Kind.Added] = B(0xB5CEA8), [Kind.Removed] = B(0xCE9178), [Kind.Meta] = B(0xDCDCAA),
    };
}
