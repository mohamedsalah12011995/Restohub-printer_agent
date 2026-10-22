using Newtonsoft.Json;
using Xunit;

namespace PrintingAgent.Tests
{
    public sealed class SettingTests
    {
        [Fact]
        public void OptionalDurableQueueFields_AreDeserialized()
        {
            const string json = @"{
                ""SignalrURL"": ""PrintingHub"",
                ""GetOrderRecipeAPI"": ""Order/GetOrderRDLC"",
                ""UpdateOrderPrintingStatusAPI"": ""Order/SetPrintedOrderItems"",
                ""AuthAPI"": ""Auth/login/printingAgent"",
                ""ServerURL"": ""https://backend.example/"",
                ""WhatsAppSendMessageAPI"": ""OTP/SendDocument"",
                ""WhatsAppSendDocumentAPI"": ""OTP/SendDocumentForm"",
                ""QueueDirectory"": ""D:\\RestoHub\\PrintQueue"",
                ""MaxPrintAttempts"": 3
            }";

            var setting = JsonConvert.DeserializeObject<Setting>(json);

            Assert.NotNull(setting);
            Assert.Equal(@"D:\RestoHub\PrintQueue", setting.QueueDirectory);
            Assert.Equal(3, setting.MaxPrintAttempts);
            Assert.Equal("https://backend.example/", setting.ServerURL);
        }
    }
}
