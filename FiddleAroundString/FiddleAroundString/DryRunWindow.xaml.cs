using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace FiddleAroundString
{
    /// <summary>
    /// 「ファイル加工」タブの確認画面。書き換えることになるファイルと、行ごとの前後を見せる。
    /// 「確定して書き換える」を押したときだけ DialogResult が true になる(Enterキーでは確定しない)。
    /// </summary>
    public partial class DryRunWindow : Window
    {
        internal DryRunWindow(IList<FileChange> changes)
        {
            InitializeComponent();

            textBlock_Summary.Text = changes.Count + " 個のファイル、" + changes.Sum(change => change.Lines.Count)
                + " 行が変わります。まだ書き換えていません。バックアップは作らないので、内容を確認してから確定してください。";
            listBox_Files.ItemsSource = changes;
            listBox_Files.SelectedIndex = 0;
        }

        private void listBox_Files_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            FileChange change = listBox_Files.SelectedItem as FileChange;
            dataGrid_Lines.ItemsSource = (change == null) ? null : change.Lines;
        }

        private void button_Commit_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }
    }
}
