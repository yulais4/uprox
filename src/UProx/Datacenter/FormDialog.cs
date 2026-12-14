using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UProx.Core;
using UProx.Helpers;
using UProx.Localization;

namespace UProx.Datacenter;

/// <summary>Builds a ContentDialog from a <see cref="FormSpec"/>, validates it and runs Submit (errors stay in the dialog).</summary>
public static class FormDialog
{
    private sealed record Combo(string Value, string Text)
    {
        public override string ToString() => Text;
    }

    public static async Task<bool> ShowAsync(XamlRoot root, ProxmoxClient client, FormSpec spec, JsonElement? row, IReadOnlyList<JsonElement> rows)
    {
        var editing = row.HasValue;
        var fields = spec.Fields.Where(f => !(editing && f.CreateOnly)).ToList();
        var inputs = new Dictionary<Field, FrameworkElement>();
        var originals = new Dictionary<string, string>();

        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false };
        var panel = new StackPanel { Spacing = 12, Width = 460 };
        panel.Children.Add(error);

        foreach (var f in fields)
        {
            var original = row is { } r ? J.S(r, f.Key) : "";
            if (editing) originals[f.Key] = original;
            var value = editing ? original : f.Default ?? "";
            var header = f.Required ? f.Label + " *" : f.Label;

            FrameworkElement input;
            switch (f.Kind)
            {
                case FieldKind.Password:
                    input = new PasswordBox { Header = header, Password = value, PlaceholderText = f.Placeholder ?? "" };
                    break;
                case FieldKind.Bool:
                    var on = value.Length == 0 ? (f.Default is "1") : value is "1" or "true";
                    input = new ToggleSwitch { Header = f.Label, IsOn = on };
                    break;
                case FieldKind.Number:
                    input = new NumberBox
                    {
                        Header = header,
                        Value = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN,
                        PlaceholderText = f.Placeholder ?? "",
                        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                    };
                    break;
                case FieldKind.Combo:
                    var options = f.Options?.ToList() ?? new List<(string Value, string Text)>();
                    if (f.LoadOptions != null)
                    {
                        try
                        {
                            options.AddRange(await f.LoadOptions(client));
                        }
                        catch (Exception ex)
                        {
                            Services.Log.Info($"Options for {f.Key}: {ex.Message}");
                        }
                    }
                    var items = options.Select(o => new Combo(o.Value, o.Text)).ToList();
                    if (value.Length > 0 && items.All(i => i.Value != value)) items.Add(new Combo(value, value));
                    var cb = new ComboBox
                    {
                        Header = header,
                        ItemsSource = items,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        IsEditable = f.Editable,
                        PlaceholderText = f.Placeholder ?? "",
                    };
                    cb.SelectedItem = items.FirstOrDefault(i => i.Value == value);
                    if (f.Editable && cb.SelectedItem is null) cb.Text = value;
                    input = cb;
                    break;
                case FieldKind.MultiLine:
                    input = new TextBox { Header = header, Text = value, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, PlaceholderText = f.Placeholder ?? "" };
                    break;
                default:
                    input = new TextBox { Header = header, Text = value, PlaceholderText = f.Placeholder ?? "" };
                    break;
            }
            inputs[f] = input;
            panel.Children.Add(input);
        }

        string Read(Field f) => inputs[f] switch
        {
            PasswordBox p => p.Password,
            ToggleSwitch t => t.IsOn ? "1" : "0",
            NumberBox n => double.IsNaN(n.Value) ? "" : n.Value.ToString(CultureInfo.InvariantCulture),
            ComboBox c => c.SelectedItem is Combo item ? item.Value : (c.IsEditable ? c.Text?.Trim() ?? "" : ""),
            TextBox t => f.Kind == FieldKind.MultiLine ? t.Text.Replace("\r\n", "\n").Replace('\r', '\n') : t.Text.Trim(),
            _ => "",
        };

        var dialog = new ContentDialog
        {
            Title = spec.Title,
            Content = new ScrollViewer { Content = panel, MaxHeight = 620 },
            PrimaryButtonText = editing ? L.T("Сохранить", "Save") : L.T("Создать", "Create"),
            CloseButtonText = L.T("Отмена", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        var ok = false;
        Func<Task>? then = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var result = new FormResult();
                foreach (var f in fields)
                {
                    var v = Read(f);
                    if (f.Required && v.Length == 0)
                    {
                        error.Message = L.T($"Заполните поле «{f.Label}».", $"Field \"{f.Label}\" is required.");
                        error.IsOpen = true;
                        args.Cancel = true;
                        return;
                    }
                    if (v.Length > 0) result.Values[f.Key] = v;
                    if (editing)
                    {
                        var orig = originals[f.Key];
                        if (f.Kind == FieldKind.Bool && orig.Length == 0) orig = f.Default ?? "0";
                        if (v.Length > 0 && v != orig) result.Changed[f.Key] = v;
                        if (v.Length == 0 && orig.Length > 0) result.Cleared.Add(f.Key);
                    }
                }

                dialog.IsPrimaryButtonEnabled = false;
                var ctx = new FormContext { Client = client, Form = result, Row = row, Rows = rows, XamlRoot = root };
                await spec.Submit(ctx);
                then = ctx.ThenShow;
                ok = true;
            }
            catch (Exception ex)
            {
                error.Message = Dialogs.Describe(ex);
                error.IsOpen = true;
                args.Cancel = true;
            }
            finally
            {
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };

        await Dialogs.ShowAsync(dialog, root);
        if (ok && then != null) await then();
        return ok;
    }
}
