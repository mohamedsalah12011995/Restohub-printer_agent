using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent.Models
{
        public class OrderRDLC
        {
            public int Id { get; set; }
            public string LogoUrl { get; set; }
            public string SerialNo { get; set; }
            public string BranchName { get; set; }
            public string OrderType { get; set; }
            public string DateCreated { get; set; }
            public string DateTime { get; set; }
            public string CustomerName { get; set; }
            public string CustomerPhone { get; set; }
            public string Car { get; set; }

            public string TotalAmount { get; set; }
            public string SubTotal { get; set; }
            public string DeliveryPartner { get; set; }
            public string Discount { get; set; }
            public string Voucher { get; set; }
            public string ServiceFee { get; set; }
            public string DiningTableName { get; set; }
        public bool? IsSelfOrder { get; set; }

        public List<OrderItemRDLC> OrderItems { get; set; }

        }

    public class OrderItemRDLC
    {
        public int Id { get; set; }
        public string Quantity { get; set; }
        public string ItemName { get; set; }
        public string TotalPrice { get; set; }
        public int? CategoryId { get; set; }

        public bool? IsPrinted { get; set; }
    }
}
