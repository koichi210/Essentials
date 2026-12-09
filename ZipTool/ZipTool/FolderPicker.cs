using System.IO;
using Forms = System.Windows.Forms;

namespace ZipTool
{
    /// <summary>フォルダ選択ダイアログ(最初に開く場所を指定できる)</summary>
    internal static class FolderPicker
    {
        /// <summary>選んだフォルダ。キャンセルなら null。initialFolder が実在しなければ、Windows任せの場所で開く</summary>
        public static string Pick(string description, string initialFolder)
        {
            using (var dialog = new Forms.FolderBrowserDialog { Description = description, ShowNewFolderButton = true })
            {
                if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
                {
                    dialog.InitialDirectory = initialFolder;
                    dialog.SelectedPath = initialFolder;
                }
                return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.SelectedPath : null;
            }
        }
    }
}
