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
    public partial class PrintTest : Form
    {
        public PrintTest()
        {
            InitializeComponent();
        }

        private async void button1_Click(object sender, EventArgs e)
        {
            if (!DurableModePolicy.ShouldAllowPrintTest(Main.Setting.DurableJobsEnabled))
            {
                MessageBox.Show("PrintTest is disabled in durable mode. Use the durable print queue / server reprint so the job has a lease and ACK.");
                Close();
                return;
            }
            await Main._printChannel.Writer.WriteAsync((int.Parse(txt_OrderId.Text),1));
            Main.ChangeGridData(
            Main.Instance.dgv1,
            "TestOrder",
            txt_OrderId.Text,"",
            DateTime.Now.ToString(),
            Color.LightBlue);

            this.Close();
        }
    }
}
