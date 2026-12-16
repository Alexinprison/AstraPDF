using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AstraPDF
{
    internal sealed class InputDialog : Window
    {
        private readonly TextBox entry;
        private readonly PasswordBox secret;
        private readonly CheckBox option;
        public string Value => secret == null ? entry.Text : secret.Password;
        public bool Option => option?.IsChecked == true;

        public InputDialog(Window owner, string title, string prompt, string initial = "", string optionText = null,
            bool optionDefault = false, bool multiline = false, bool password = false)
        {
            Style = (Style)FindResource(typeof(Window));
            Owner = owner;
            Title = title;
            Width = 466;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var layout = new StackPanel { Margin = new Thickness(22) };
            layout.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 11) });
            if (password)
            {
                secret = new PasswordBox { Padding = new Thickness(7), MaxLength = 256 };
                layout.Children.Add(secret);
            }
            else
            {
                entry = new TextBox { Text = initial, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
                    Height = multiline ? 112 : 34, MaxLength = 32000,
                    VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden };
                layout.Children.Add(entry);
            }
            if (optionText != null)
            {
                option = new CheckBox { Content = optionText, IsChecked = optionDefault, Margin = new Thickness(0, 12, 0, 0) };
                layout.Children.Add(option);
            }
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            actions.Children.Add(new Button { Content = Lang.T("Cancel", "取消"), MinWidth = 70, IsCancel = true });
            var ok = new Button { Content = Lang.T("OK", "确定"), MinWidth = 76, Style = (Style)FindResource("Primary"), IsDefault = true };
            ok.Click += (s, e) => DialogResult = true;
            actions.Children.Add(ok);
            layout.Children.Add(actions);
            Content = layout;
            ContentRendered += (s, e) =>
            {
                if (secret != null) Keyboard.Focus(secret);
                else { Keyboard.Focus(entry); entry.SelectAll(); }
            };
        }
    }
}
