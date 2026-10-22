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

        /// <summary>
        /// Optional durable print queue directory. Relative paths are resolved
        /// against the agent's working directory. Defaults to "PrintQueue".
        /// </summary>
        public string QueueDirectory;

        /// <summary>
        /// Optional maximum number of print attempts per printer job. Defaults to 5.
        /// </summary>
        public int? MaxPrintAttempts;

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
