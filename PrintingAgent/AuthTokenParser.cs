using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace PrintingAgent
{
    public static class AuthTokenParser
    {
        private static readonly string[] TokenNames = { "token", "accessToken", "access_token", "jwt" };

        public static bool TryExtract(object data, out string token)
        {
            token = null;
            if (data == null) return false;

            var text = data as string;
            if (text != null) return TryUse(text, out token);

            var value = data as JValue;
            if (value != null) return TryUse(value.Value as string, out token);

            var obj = data as JObject;
            if (obj != null)
            {
                foreach (var property in obj.Properties())
                {
                    foreach (var name in TokenNames)
                    {
                        if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
                            TryUse(property.Value.Value<string>(), out token))
                            return true;
                    }
                }
                return false;
            }

            var dictionary = data as IDictionary<string, object>;
            if (dictionary != null)
            {
                foreach (var pair in dictionary)
                {
                    foreach (var name in TokenNames)
                    {
                        if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase) &&
                            TryUse(pair.Value as string, out token))
                            return true;
                    }
                }
            }

            return false;
        }

        private static bool TryUse(string candidate, out string token)
        {
            token = null;
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            candidate = candidate.Trim();
            var parts = candidate.Split('.');
            if (parts.Length != 3) return false;

            foreach (var part in parts)
            {
                if (part.Length == 0) return false;
                foreach (var ch in part)
                {
                    var valid = (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') ||
                                (ch >= '0' && ch <= '9') || ch == '-' || ch == '_';
                    if (!valid) return false;
                }
            }

            token = candidate;
            return true;
        }
    }
}
