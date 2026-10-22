using System;
using System.Collections.Generic;
using PrintingAgent.Models;

namespace PrintingAgent.Tests
{
    internal static class TestData
    {
        public static readonly DateTime Now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        public static PrintRecord CreateRecord(
            int orderId = 100,
            int printerId = 1,
            bool isDefault = true,
            string printerName = "Main printer",
            string ipAddress = "127.0.0.1",
            int itemCount = 2)
        {
            var order = new OrderRDLC
            {
                Id = orderId,
                SerialNo = "S" + orderId,
                BranchName = "Test branch",
                OrderType = "DineIn",
                LogoUrl = "https://example.test/logo.png",
                CustomerPhone = "123456789",
                TotalAmount = "20",
                SubTotal = "20",
                DateCreated = "2026-01-01",
                DateTime = "12:00",
                OrderItems = new List<OrderItemRDLC>()
            };

            for (var i = 0; i < itemCount; i++)
            {
                order.OrderItems.Add(new OrderItemRDLC
                {
                    Id = (orderId * 10) + i,
                    ItemName = "Item " + i,
                    Quantity = "1",
                    TotalPrice = "10",
                    CategoryId = 1,
                    IsPrinted = false
                });
            }

            return new PrintRecord
            {
                PrintData = order,
                Printer = new PrinterDto
                {
                    Id = printerId,
                    Name = printerName,
                    IPAddress = ipAddress,
                    Port = "9100",
                    IsDefault = isDefault,
                    BranchId = 1
                }
            };
        }
    }
}
