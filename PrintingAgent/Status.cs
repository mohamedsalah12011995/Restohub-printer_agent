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
    public partial class Status : Form
    {
        public Status()
        {
            InitializeComponent();
        }

        private void Status_Load(object sender, EventArgs e)
        {
            try
            {
                lock (Main.status)
                {
                    foreach (LogEx lex in Main.status)
                    {
                        dataGridView1.Rows.Add(lex.function, lex.message, lex.time);
                    }
                }
            }
            catch
            { }
        }

        private void royalButton1_Click(object sender, EventArgs e)
        {
            this.Close();
        }
    }
}
