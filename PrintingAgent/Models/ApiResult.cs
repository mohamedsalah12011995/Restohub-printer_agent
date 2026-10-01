using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace PrintingAgent.Models
{
    public class ApiResult
    {

        [JsonPropertyName("header")]
        public ResponseContent Header { get; set; }

        [JsonPropertyName("data")]
        public object Data { get; set; }

    }

    public class PrintResult
    {

        [JsonPropertyName("header")]
        public ResponseContent Header { get; set; }

        [JsonPropertyName("data")]
        public List<PrintRecord> Data { get; set; }

    }

    public class ResponseContent
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }
        [JsonPropertyName("code")]
        public int Code { get; set; }
        [JsonPropertyName("message")]
        public string Message { get; set; }
        [JsonPropertyName("messageEn")]
        public string MessageEn { get; set; }
        [JsonPropertyName("hasArabicContent")]
        public bool HasArabicContent { get; set; } = true;
        [JsonPropertyName("hasEnglishContent")]
        public bool HasEnglishContent { get; set; } = true;
        [JsonPropertyName("customMessage")]
        public string CustomMessage { get; set; }
        [JsonPropertyName("customMessageEn")]
        public string CustomMessageEn { get; set; }
        [JsonPropertyName("transType")]
        public string TransType { get; set; }
        [JsonPropertyName("duration")]
        public string Duration { get; set; }
        public dynamic Errors { get; set; }
    }

    public record PrintRecord()
    {
        public OrderRDLC PrintData { get; set; }
        public PrinterDto Printer { get; set; }
    }

    public class PrinterDto
    {
        public int? Id { get; set; }
        public string Name { get; set; }
        public string IPAddress { get; set; }
        public string Port { get; set; }
        public bool? IsDefault { get; set; }

        public int? BranchId { get; set; }
    }
    }

