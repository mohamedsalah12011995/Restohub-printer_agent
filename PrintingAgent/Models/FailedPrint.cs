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
        public string documentKey;
        public bool ambiguous;

        public FailedPrint(int OrderId, string Message, DateTime Time)
            : this(OrderId, Message, Time, null, false)
        {
        }

        public FailedPrint(int OrderId, string Message, DateTime Time, string DocumentKey, bool Ambiguous)
        {
            message = Message;
            time = Time;
            orderId = OrderId;
            documentKey = DocumentKey;
            ambiguous = Ambiguous;
        }
    }
}
