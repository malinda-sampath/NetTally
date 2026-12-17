using System;
using System.Drawing;
using System.Windows.Forms;

namespace NetTally
{
    /// <summary>Small dark modal for entering the monthly data cap in GB. 0 means no cap.</summary>
    internal sealed class CapDialog : Form
    {
        private readonly NumericUpDown _value;

        private CapDialog(double currentGb, float scale)
        {
            Func<int, int> s = delegate(int px) { return (int)Math.Round(px * scale); };

            Text = "Monthly data cap";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen; // owner may be hidden (opened from the tray)
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(s(320), s(140));

            Label prompt = new Label();
            prompt.Text = "Warn me as this month's usage approaches:";
            prompt.AutoSize = true;
            prompt.ForeColor = Theme.Text;
            prompt.Location = new Point(s(16), s(18));

            _value = new NumericUpDown();
            _value.Minimum = 0;
            _value.Maximum = 1000000;
            _value.DecimalPlaces = 1;
            _value.Increment = 1;
            _value.ThousandsSeparator = true;
            _value.Value = Clamp(currentGb);
            _value.BackColor = Theme.Control;
            _value.ForeColor = Theme.Text;
            _value.BorderStyle = BorderStyle.FixedSingle;
            _value.Width = s(110);
            _value.Location = new Point(s(16), s(48));

            Label unit = new Label();
            unit.Text = "GB  (0 = no cap)";
            unit.AutoSize = true;
            unit.ForeColor = Theme.TextDim;
            unit.Location = new Point(s(16) + _value.Width + s(8), s(50));

            Button ok = new Button();
            ok.Text = "Save";
            ok.DialogResult = DialogResult.OK;
            StyleButton(ok, s);
            ok.Location = new Point(ClientSize.Width - s(16) - ok.Width, s(96));

            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            StyleButton(cancel, s);
            cancel.Location = new Point(ok.Left - s(8) - cancel.Width, s(96));

            Controls.Add(prompt);
            Controls.Add(_value);
            Controls.Add(unit);
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(Handle);
        }

        /// <summary>Shows the dialog. Returns the chosen cap in GB, or null if cancelled.</summary>
        public static double? Show(IWin32Window owner, double currentGb, float scale)
        {
            using (CapDialog dialog = new CapDialog(currentGb, scale))
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
                return (double)dialog._value.Value;
            }
        }

        private static decimal Clamp(double gb)
        {
            if (gb < 0) return 0;
            if (gb > 1000000) return 1000000;
            return (decimal)gb;
        }

        private static void StyleButton(Button b, Func<int, int> s)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Theme.Grid;
            b.BackColor = Theme.Control;
            b.ForeColor = Theme.Text;
            b.Size = new Size(s(80), s(28));
        }
    }
}
