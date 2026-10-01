using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent.Models
{
    public class OrderItemDTO
    {
        public int? Id { get; set; }
        public int? OrderId { get; set; }
        public int? ItemId { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }

        public string ImageUrl { get; set; }
        public int? Quantity { get; set; }
        public decimal? Price { get; set; }

        public decimal? TotalPrice { get; set; }
        public string Notes { get; set; }
        public int? OfferId { get; set; }
        public decimal? OfferPrice { get; set; }


        public List<OrderItemVariationDTO> SelectedVariations { get; set; }
        public List<OrderItemAddonDTO> SelectedAddons { get; set; }
        public List<OrderItemExtraDTO> SelectedExtras { get; set; }
    }
}
