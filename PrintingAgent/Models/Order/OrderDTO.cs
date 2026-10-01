using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent.Models
{
    public class OrderDTO
    {
        public int? Id { get; set; }
        public string Status { get; set; }
        public string OrderType { get; set; }
        public string PaymentMethod { get; set; }
        public string PaymentStatus { get; set; }
        public int? BranchId { get; set; }
        public string BranchName { get; set; }
        public string VoucherCode { get; set; }

        public string Address { get; set; }
        public int? CustomerAddressId { get; set; }

        public double? Longitude { get; set; }
        public double? Latitude { get; set; }
        public int? NumberOfPersons { get; set; }
        public DateTime? DateTime { get; set; }
        public string CarType { get; set; }
        public string CarNumber { get; set; }
        public string CarColor { get; set; }
        public string PhoneNumber { get; set; }
        //   public string TokenNumber { get; set; }
        public string CustomerId { get; set; }
        public string CustomerName { get; set; }
        public string CustomerPhone { get; set; }
        public string CustomerEmail { get; set; }

        //public string BuildingName { get; set; }
        //public string ApartmentNumber { get; set; }
        //public string Floor { get; set; }
        //public string Street { get; set; }
        public string CreatedBy { get; set; }
        public string UpdatedBy { get; set; }
        public string DateCreated { get; set; }
        public string DateUpdated { get; set; }
        public decimal? Discount { get; set; } = 0;
        public string DiscountType { get; set; }
        public decimal? SubTotal { get; set; }
        public decimal? TotalAmount { get; set; }
        public string Note { get; set; }
        public string DeliveryBoyId { get; set; }
        public string DeliveryBoyName { get; set; }
        public int? DeliveryPartnerId { get; set; }
        public string DeliveryPartnerName { get; set; }
        public double? DeliveryPartnerPrice { get; set; }
        // new fields
        public string? ExternalOrderNO { get; set; }
        public string? DiscountCode { get; set; }
        public decimal? TotalTaxes { get; set; }
        public decimal? TotalCharges { get; set; }
        public decimal? TotalDiscount { get; set; }
        public DateTime? Pickup_Datetime { get; set; }
        public DateTime? Delivery_Datetime { get; set; }
        public bool? OrderScheduled { get; set; }
        public bool IsEditing { get; set; }
        //
        public int? SerialNo { get; set; }
        public string? LogoUrl { get; set; }
        public decimal? VoucherDiscountValue { get; set; }
        public decimal? OfferTotalPrice { get; set; }

        public List<OrderItemDTO> OrderItems { get; set; }

        public string MainDeliveryBoyId { get; set; }
        public string MainDeliveryBoyName { get; set; }
        public bool ActionEnabled { get; set; } = true;
        public decimal? ServiceFee { get; set; }
        public int? DiningTableId { get; set; }
        public string? DiningTableName { get; set; }
        public decimal? PointsDiscountAmount { get; set; }
        public bool? IsSelfOrder { get; set; }
    }
}
