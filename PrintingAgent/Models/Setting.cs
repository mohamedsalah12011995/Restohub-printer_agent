using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public class Setting
    {
        public string ServerURL;
        public string SignalrURL;
        public string GetOrderRecipeAPI;
        public string UpdateOrderPrintingStatusAPI;
        public string AuthAPI;
        public string WhatsAppSendMessageAPI;
        public string WhatsAppSendDocumentAPI;
        public bool DurableJobsEnabled;
        public bool RequirePaperStartedAck = true;
        public string PrintJobsAPI = "/api/PrintJobs";
        public int DurablePollSeconds = 15;
        public bool PromptForPairingCode = true;
        public bool AutoStart;
        public int PrinterWriteTimeoutSeconds = 15;
        public int PrinterConnectTimeoutSeconds = 3;

        public Setting(string signalrURL, string getOrderRecipeAPI, string updateOrderPrintingStatusAPI, 
            string authAPI, string serverURL,string whatsAppSendMessageAPI, string whatsAppSendDocumentAPI)
        {
            GetOrderRecipeAPI = getOrderRecipeAPI;
            SignalrURL = signalrURL;
            UpdateOrderPrintingStatusAPI = updateOrderPrintingStatusAPI;
            AuthAPI = authAPI;
            ServerURL = serverURL;
            WhatsAppSendMessageAPI = whatsAppSendMessageAPI;
            WhatsAppSendDocumentAPI = whatsAppSendDocumentAPI;
        }
    }
}
