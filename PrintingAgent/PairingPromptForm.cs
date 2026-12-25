using System;
using System.Drawing;
using System.Windows.Forms;

namespace PrintingAgent
{
    public class PairingPromptForm : Form
    {
        private readonly TextBox _code = new TextBox();
        public string PairingCode => _code.Text.Trim();

        public PairingPromptForm()
        {
            Text = "Pair print device";
            Width = 420; Height = 190;
            StartPosition = FormStartPosition.CenterParent;
            var label = new Label
            {
                Text = "Enter the one-time pairing code from RestoHub (Cancel keeps transitional staff mode):",
                Left = 16, Top = 16, Width = 372, Height = 42
            };
            _code.Left = 16; _code.Top = 66; _code.Width = 372;
            var ok = new Button { Text = "Pair", Left = 232, Top = 108, Width = 76, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 316, Top = 108, Width = 76, DialogResult = DialogResult.Cancel };
            Controls.AddRange(new Control[] { label, _code, ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
        }
    }
}
