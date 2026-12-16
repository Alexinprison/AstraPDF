using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace AstraPDF
{
    internal partial class SplitDialog : Window
    {
        private readonly int pages;
        public int[] Cuts { get; private set; }
        public string Folder => Path.GetFullPath(FolderBox.Text.Trim());

        internal SplitDialog(Window owner, int count, int current, string directory, bool encrypted)
        {
            InitializeComponent();
            Lang.Apply(this);
            Owner = owner;
            pages = count;
            CutsLabel.Text = Lang.T($"Split after these pages (1–{count - 1}). Separate page numbers with commas.",
                $"在哪些页之后拆分？可输入 1–{count - 1}，多个页码用逗号分隔。");
            CutBox.Text = Math.Min(current, pages - 1).ToString();
            FolderBox.Text = directory;
            EncryptionInfo.Visibility = encrypted ? Visibility.Visible : Visibility.Collapsed;
            ContentRendered += (s, e) => { CutBox.Focus(); CutBox.SelectAll(); };
        }

        private void UpdatePreview(object sender, RoutedEventArgs e)
        {
            if (pages < 2 || SplitButton == null) return;
            bool each = EveryPage.IsChecked == true;
            CutBox.IsEnabled = !each;
            if (each) Cuts = Enumerable.Range(1, pages - 1).ToArray();
            else
            {
                var words = CutBox.Text.Split(new[] { ',', '，', '、', ' ', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
                Cuts = words.Select(s => int.TryParse(s, out var n) ? n : 0).Distinct().OrderBy(n => n).ToArray();
            }
            bool valid = Cuts.Length > 0 && Cuts[0] >= 1 && Cuts[Cuts.Length - 1] < pages;
            SplitButton.IsEnabled = valid && Directory.Exists(FolderBox.Text.Trim());
            if (!valid) Preview.Text = Lang.T("Enter valid page numbers before the last page.", "请输入最后一页之前的有效页码。");
            else if (!SplitButton.IsEnabled) Preview.Text = Lang.T("Select an existing output folder.", "请选择已存在的输出文件夹。");
            else Preview.Text = Lang.T($"A new folder will contain {Cuts.Length + 1} PDFs.",
                $"将在此位置新建文件夹，保存 {Cuts.Length + 1} 份 PDF。");
        }

        private sealed class NativeOwner : Forms.IWin32Window
        {
            public IntPtr Handle { get; }
            internal NativeOwner(Window window) { Handle = new WindowInteropHelper(window).Handle; }
        }

        private void Browse(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog { Description = Lang.T("Choose where to save the split PDFs", "选择拆分文件的输出位置"), SelectedPath = FolderBox.Text.Trim() })
                if (dialog.ShowDialog(new NativeOwner(this)) == Forms.DialogResult.OK) FolderBox.Text = dialog.SelectedPath;
        }
        private void Accept(object sender, RoutedEventArgs e) { if (SplitButton.IsEnabled) DialogResult = true; }
    }
}
