using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent.Models
{
    public class OrderItemVariationDTO
    {
        public int? Id { get; set; }
        public string VariationName { get; set; }
        public string Attributename { get; set; }
        public decimal? AdditionalPrice { get; set; }
        public int? OrderItemId { get; set; }
    }
}
