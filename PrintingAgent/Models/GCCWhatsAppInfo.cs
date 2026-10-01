using Microsoft.AspNetCore.Http;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent.Models
{ 
    public class GccWhatsAppInfo
    {
        public string[] Numbers { get; set; }
        public string Message { get; set; }

        public IFormFile File { get; set; }
    }
}
