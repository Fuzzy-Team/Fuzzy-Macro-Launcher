using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FuzzyMacroLauncher
{
    // A dark window over the launcher's: its content above a row of buttons.
    class Dialog : Window
    {
        public readonly StackPanel Body = new StackPanel { Spacing = 12, Width = 420 };
        // The first button, which Enter presses. Turned off while what's entered can't be used.
        public FlatButton Main;
        int result = -1;

        public Dialog(string title, params string[] choices)
        {
            Title = title;
            Background = Look.Background;
            FontFamily = Look.Poppins;
            FontSize = 13;
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            for (int i = 0; i < choices.Length; i++)
            {
                int index = i;
                var button = new FlatButton(choices[i], i == 0 ? ButtonKind.Primary : ButtonKind.Quiet) { Height = 36, MinWidth = 100, IsDefault = i == 0 };
                button.Click += (s, e) =>
                {
                    result = index;
                    Close();
                };
                if (i == 0) Main = button;
                buttons.Children.Add(button);
            }
            Content = new StackPanel { Margin = new Thickness(24), Children = { Body, buttons } };
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape && !e.Handled) Close();
        }

        // The index of the button clicked, or -1 when the window was closed.
        public async Task<int> Ask(MainWindow owner)
        {
            // A dialog needs a window to belong to, and the launcher may be in the tray.
            if (!owner.IsVisible) owner.ShowLauncher();
            await ShowDialog(owner);
            return result;
        }
    }

    static class Dialogs
    {
        // A message with one button per choice. The first is the main one and the last is the way out. details is
        // something to scroll through, like the newest commits. Returns the index of the button clicked, or -1 when the
        // window was closed.
        public static Task<int> Choose(MainWindow owner, string title, string message, string details, params string[] choices)
        {
            var dialog = new Dialog(title, choices);
            var heading = Look.Paragraph(title, null, 16);
            heading.FontWeight = FontWeight.SemiBold;
            dialog.Body.Children.Add(heading);
            dialog.Body.Children.Add(Look.Paragraph(message));
            if (!string.IsNullOrEmpty(details))
            {
                dialog.Body.Children.Add(new TextBox
                {
                    Text = details.Trim(),
                    AcceptsReturn = true,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    Height = 160,
                    FontSize = 12,
                    IsTabStop = false,
                });
            }
            return dialog.Ask(owner);
        }

        public static Task<int> Tell(MainWindow owner, string title, string message)
        {
            return Choose(owner, title, message, null, "OK");
        }
    }
}
