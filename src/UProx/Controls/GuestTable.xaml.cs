using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Controls;
using UProx.Core.Models;
using UProx.Helpers;
using UProx.Pages;
using UProx.ViewModels;

namespace UProx.Controls;

/// <summary>Table of VMs and containers with their load; a click opens the guest.</summary>
public sealed partial class GuestTable : UserControl
{
    public ObservableCollection<GuestRow> Rows { get; } = new();

    public GuestTable() => InitializeComponent();

    /// <summary>Shows the guests, updating the rows in place.</summary>
    public void Show(IReadOnlyList<ClusterResource> guests)
    {
        var byId = guests.ToDictionary(g => g.Id);
        CollectionSync.Sync(Rows, guests.Select(g => new GuestRow(g)).ToList(), g => g.Id, (a, b) => a.Update(byId[b.Id]));
    }

    private void Item_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GuestRow g) ShellPage.Current?.SelectResource(g.Id);
    }
}
