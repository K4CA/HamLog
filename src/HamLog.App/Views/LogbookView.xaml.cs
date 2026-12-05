using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HamLog.App.ViewModels;

namespace HamLog.App.Views;

public partial class LogbookView : UserControl
{
    public LogbookView()
    {
        InitializeComponent();
    }

    private void Contacts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not LogbookViewModel viewModel) return;
        if (sender is not DataGrid grid) return;

        var selected = grid.SelectedItems.OfType<QsoRow>().ToList();
        viewModel.UpdateSelection(selected);
    }

    private void Contacts_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not LogbookViewModel viewModel) return;
        if (viewModel.SelectedRow is null) return;
        if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is null) return;

        if (viewModel.EditQsoCommand.CanExecute(null)) viewModel.EditQsoCommand.Execute(null);
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match) return match;
            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }
}
