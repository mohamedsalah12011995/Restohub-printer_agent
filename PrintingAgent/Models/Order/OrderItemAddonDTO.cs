using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent.Models
{
    public class OrderItemAddonDTO
    {
        public int? Id { get; set; }
        public string ExtraName { get; set; }
        public decimal? AdditionalPrice { get; set; }
        public int? OrderItemId { get; set; }
        public int Quantity { get; set; } = 1; // Default 1
    }
}
