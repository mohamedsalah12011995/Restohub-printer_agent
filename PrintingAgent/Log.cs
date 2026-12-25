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
                foreach (LogEx lex in Main.logs.Snapshot())
                {
                    dataGridView1.Rows.Add(lex.function, lex.message, lex.time);
                }


            //    Main.FailedPrints.Add(new FailedPrint(1253, "test", DateTime.Now));

                foreach (FailedPrint lex in Main.FailedPrints.Snapshot())
                {
                    poisonDataGridView1.Rows.Add(lex.orderId, lex.message, lex.time);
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
            btn.UseColumnTextForButtonValue = true; 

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
            if (e.RowIndex < 0)
                return;

            if (poisonDataGridView1.Columns[e.ColumnIndex].Name == "Action")
            {
              await SafeAsync.RunAsync(async () =>
              {
              //  var orderId =  poisonDataGridView1.Rows[e.RowIndex].Cells[0].Value;

              //  var orderId = poisonDataGridView1.Rows[e.RowIndex].Cells["OrderId"].Value;

               // var orderId = Main.FailedPrints[e.RowIndex].orderId;
               // MessageBox.Show($"Clicked Order {orderId}");
                var failed = Main.FailedPrints.Snapshot();
                if (e.RowIndex >= failed.Count) return;
                await Main._printChannel.Writer.WriteAsync((failed[e.RowIndex].orderId, 1));
                Main.FailedPrints.Remove(failed[e.RowIndex]);
                poisonDataGridView1.Rows.RemoveAt(e.RowIndex);
              }, ex => Main.logs.Add(new LogEx("RePrint", ex.Message, DateTime.Now)));

                // your action here
                // Open form
                // Send API request
                // Print
                // Delete row
            }
        }
    }
}
