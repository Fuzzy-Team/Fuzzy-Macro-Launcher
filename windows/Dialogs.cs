using System;
using System.Drawing;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    static class Dialogs
    {
        // A dark message with one button per choice. The first is the main one and the last is the way out.
        // Returns the index of the button clicked, or -1 when the window was closed.
        public static int Choose(Form owner, string title, string message, params string[] choices)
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
                var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, RowCount = 2 };
                layout.Controls.Add(new Label { Text = message, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 16) }, 0, 0);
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
                layout.Controls.Add(buttons, 0, 1);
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
