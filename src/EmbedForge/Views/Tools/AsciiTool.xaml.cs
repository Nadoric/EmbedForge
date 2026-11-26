using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Tools;
using EmbedForge.Services;

namespace EmbedForge.Views.Tools;

public partial class AsciiTool : UserControl
{
    public AsciiTool()
    {
        InitializeComponent();
        Table.ItemsSource = AsciiTable.Rows;
    }

    void Search_Changed(object sender, RoutedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        IEnumerable<AsciiTable.Row> rows = AsciiTable.Rows;
        if (CtrlBox.IsChecked == true) rows = rows.Where(r => r.Dec < 32 || r.Dec == 127);
        if (q.Length > 0)
        {
            bool isNum = Ui.TryParseInt(q, out var n);
            rows = rows.Where(r =>
                (q.Length == 1 && r.Char == q) ||
                (isNum && r.Dec == n) ||
                r.Hex.Equals(q, StringComparison.OrdinalIgnoreCase) ||
                r.Char.Equals(q, StringComparison.OrdinalIgnoreCase) ||
                (q.Length > 1 && r.Note.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }
        Table.ItemsSource = rows.ToList();
    }
}
