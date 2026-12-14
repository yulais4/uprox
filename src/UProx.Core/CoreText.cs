namespace UProx.Core;

/// <summary>Language of error messages produced by the core library (set by the app).</summary>
public static class CoreText
{
    public static bool Russian { get; set; }

    internal static string T(string ru, string en) => Russian ? ru : en;
}
