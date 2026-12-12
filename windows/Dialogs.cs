using System;
using System.Drawing;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    // What a message can show besides its text: something to scroll through, like a release's notes, and a
    // checkbox, whose answer is left in Checked.
    class DialogOptions
    {
        public string Details;
        public string CheckText;
        public bool Checked;
    }

    static class Dialogs
    {
        public static int Choose(Form owner, string title, string message, params string[] choices)
        {
            return Choose(owner, title, message, (DialogOptions)null, choices);
        }

        // A dark message with one button per choice. The first is the main one and the last is the way out.
        // Returns the index of the button clicked, or -1 when the window was closed.
        public static int Choose(Form owner, string title, string message, DialogOptions options, params string[] choices)
        {
            int result = -1;
            using (var dialog = new Form
            {
                Text = title,
                Font = owner.Font,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(12),
            })
            {
                var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1 };
                int row = 0;
                layout.Controls.Add(new Label { Text = message, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 16) }, 0, row++);
                if (options != null && !string.IsNullOrEmpty(options.Details))
                {
                    layout.Controls.Add(new TextBox
                    {
                        Text = options.Details.Trim().Replace("\r\n", "\n").Replace("\n", "\r\n"),
                        Multiline = true,
                        ReadOnly = true,
                        ScrollBars = ScrollBars.Vertical,
                        Size = new Size(420, 150),
                        Margin = new Padding(0, 0, 0, 16),
                        TabStop = false,
                    }, 0, row++);
                }
                if (options != null && !string.IsNullOrEmpty(options.CheckText))
                {
                    var check = new CheckBox { Text = options.CheckText, AutoSize = true, Checked = options.Checked, Margin = new Padding(0, 0, 0, 16) };
                    check.CheckedChanged += (s, e) => options.Checked = check.Checked;
                    layout.Controls.Add(check, 0, row++);
                }
                var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
                FlatButton first = null, last = null;
                // Right to left, so the choices read in the order given.
                for (int i = choices.Length - 1; i >= 0; i--)
                {
                    int index = i;
                    var button = new FlatButton(choices[i], i == 0 ? ButtonKind.Primary : ButtonKind.Quiet);
                    button.Size = new Size(Math.Max(110, TextRenderer.MeasureText(choices[i], button.Font).Width + 40), 38);
                    button.Click += (s, e) =>
                    {
                        result = index;
                        dialog.Close();
                    };
                    buttons.Controls.Add(button);
                    if (first == null) last = button;
                    first = button;
                }
                layout.Controls.Add(buttons, 0, row);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = first;
                dialog.CancelButton = last;
                Theme.Dress(dialog);
                dialog.ShowDialog(owner);
            }
            return result;
        }
    }
}
