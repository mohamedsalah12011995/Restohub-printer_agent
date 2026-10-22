using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public static class HttpHelper
    {
        private static readonly HttpClient client = new HttpClient();

        static HttpHelper()
        {
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Accept.Clear();
            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json"));
        }

        public static async Task<string> Get(string url, string token = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);

            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        public static async Task<byte[]> GetBytes(string url, string token = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);

            // The shared client defaults to Accept: application/json for API calls.
            // A logo/CDN endpoint may honor that header and return 406 or JSON. Ask
            // for any representation and let the caller validate the image bytes.
            request.Headers.TryAddWithoutValidation("Accept", "*/*");

            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead);

            if (!response.IsSuccessStatusCode)
            {
                var responseContent = await response.Content.ReadAsStringAsync();
                throw new Exception(
                    $"HTTP {(int)response.StatusCode} - {response.ReasonPhrase}\n{responseContent}");
            }

            return await response.Content.ReadAsByteArrayAsync();
        }

        public static async Task<string> Post(string url, object body, string token = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);

            // ✅ Detect multipart
            if (body is HttpContent httpContent)
            {
                request.Content = httpContent;
            }
            else
            {
                var json = JsonConvert.SerializeObject(body);

                request.Content = new StringContent(
                    json,
                    Encoding.UTF8,
                    "application/json");
            }

            if (!string.IsNullOrWhiteSpace(token))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await client.SendAsync(request);

            var responseContent = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                throw new Exception(
                    $"HTTP {(int)response.StatusCode} - {response.ReasonPhrase}\n{responseContent}");
            }

            return responseContent;
        }

        public static async Task<string> Put(string url, object body, string token = null)
        {
            var json = JsonConvert.SerializeObject(body);

            var request = new HttpRequestMessage(HttpMethod.Put, url);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var response = await client.SendAsync(request);

            return await response.Content.ReadAsStringAsync();
        }

        public static async Task<string> Delete(string url, string token = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, url);

            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var response = await client.SendAsync(request);

            return await response.Content.ReadAsStringAsync();
        }
    }
}
