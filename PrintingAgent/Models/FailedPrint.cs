using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public class FailedPrint
    {
        public int orderId;
        public string message;
        public DateTime time;
        public FailedPrint(int OrderId, string Message, DateTime Time)
        {
            message = Message; time = Time; orderId = OrderId;
        }
    }
}
