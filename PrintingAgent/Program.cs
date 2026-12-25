using System;
using System.Windows.Forms;
using System.Threading;

namespace PrintingAgent
{
    internal static class Program
    {
        /// <summary>
        /// Uygulamanın ana girdi noktası.
        /// </summary>
        [STAThread]
        private static void Main(string[] args)
        {
            bool created;
            using (var mutex = new Mutex(true, "Local\\RestoHubPrintingAgent", out created))
            {
                if (!created)
                {
                    MessageBox.Show("RestoHub Printing Agent is already running.");
                    return;
                }
                Application.EnableVisualStyles();
#if NETCOREAPP3_1 || NET6_0 || NET7_0
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
#endif
            Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Main(args));
            }
        }
    }
}