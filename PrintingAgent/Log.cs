using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintingAgent
{
    public partial class Log : Form
    {
        public Log()
        {
            InitializeComponent();
        }

        private void Log_Load(object sender, EventArgs e)
        {
            try
            {
                AddActionButton();
                lock (Main.logs)
                {
                    foreach (LogEx lex in Main.logs)
                    {
                        dataGridView1.Rows.Add(lex.function, lex.message, lex.time);
                    }
                }


            //    Main.FailedPrints.Add(new FailedPrint(1253, "test", DateTime.Now));

                lock (Main.FailedPrints)
                {
                    foreach (FailedPrint lex in Main.FailedPrints)
                    {
                        var index = poisonDataGridView1.Rows.Add(lex.orderId, lex.message, lex.time);
                        poisonDataGridView1.Rows[index].Tag = lex;
                        poisonDataGridView1.Rows[index].Cells["Action"].Value =
                            lex.ambiguous ? "Resolve" : "Re-Print";
                    }
                }
            }
            catch
            { }
        }

        private void AddActionButton()
        {
            DataGridViewButtonColumn btn = new DataGridViewButtonColumn();

            btn.Name = "Action";
            btn.HeaderText = "Action";
            btn.Text = "Re-Print";
            btn.UseColumnTextForButtonValue = false;

            poisonDataGridView1.Columns.Add(btn);
        }

        private void royalButton1_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void TOPPL_Paint(object sender, PaintEventArgs e)
        {

        }

        private async void poisonDataGridView1_CellContentClickAsync(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
                return;

            if (poisonDataGridView1.Columns[e.ColumnIndex].Name != "Action")
                return;

            var row = poisonDataGridView1.Rows[e.RowIndex];
            var failed = row.Tag as FailedPrint;
            if (failed == null)
                return;

            if (failed.ambiguous)
            {
                var choice = MessageBox.Show(
                    "The agent could not confirm whether this document printed. Check the physical printer first.\n\n" +
                    "Yes: mark it as printed WITHOUT reprinting (recommended if the receipt is present).\n" +
                    "No: reprint it now (may create a duplicate receipt).\n" +
                    "Cancel: leave it unresolved.",
                    "Unknown print outcome",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button3);

                if (choice == DialogResult.Cancel)
                    return;

                if (choice == DialogResult.Yes)
                {
                    if (!Main.MarkAmbiguousAsPrinted(failed.orderId, failed.documentKey))
                    {
                        MessageBox.Show(
                            "The document could not be marked printed. It may already have been resolved, or the queue is unavailable.",
                            "Resolve print outcome",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }

                    RemoveFailedPrintRow(failed, e.RowIndex);
                    return;
                }
            }

            // A queue document exists only after the payload was accepted. Failures
            // before that point have no local document and must re-fetch from the
            // backend; accepted failed/ambiguous documents retry from local storage.
            var localRetry = failed.ambiguous || !string.IsNullOrWhiteSpace(failed.documentKey);
            await Main._printChannel.Writer.WriteAsync(
                (failed.orderId, 1, localRetry, failed.documentKey));
            RemoveFailedPrintRow(failed, e.RowIndex);
        }

        private void RemoveFailedPrintRow(FailedPrint failed, int rowIndex)
        {
            lock (Main.FailedPrints)
            {
                Main.FailedPrints.Remove(failed);
            }

            if (rowIndex >= 0 && rowIndex < poisonDataGridView1.Rows.Count)
                poisonDataGridView1.Rows.RemoveAt(rowIndex);
        }
    }
}
