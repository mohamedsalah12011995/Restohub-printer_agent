using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public class LogEx
    {
        public string function;
        public string message;
        public DateTime time;
        public LogEx(string Function, string Message, DateTime Time)
        {
            message = Message; time = Time; function = Function;
        }
    }
}
