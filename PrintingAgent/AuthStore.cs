using Newtonsoft.Json;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PrintingAgent
{
    public static class AuthStore
    {
        public static string AuthPath
        {
            get
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(root, "RestoHub", "PrintingAgent", "AppAuth.json");
            }
        }

        public static string LegacyAuthPath
        {
            get { return Path.Combine(Environment.CurrentDirectory, "AppAuth.json"); }
        }

        public static void Save(Auth auth)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AuthPath));
            File.WriteAllText(AuthPath, JsonConvert.SerializeObject(auth.ToStored(Protect)));
        }

        public static Auth Load()
        {
            var path = File.Exists(AuthPath) ? AuthPath : LegacyAuthPath;
            if (!File.Exists(path))
                return new Auth();

            var auth = JsonConvert.DeserializeObject<Auth>(File.ReadAllText(path)) ?? new Auth();
            auth.RestoreToken(Unprotect);

            if (string.Equals(path, LegacyAuthPath, StringComparison.OrdinalIgnoreCase))
            {
                // Migrate branch/user only, then overwrite the legacy file without
                // any password or plain token. The tracked Git copy/history is untouched.
                var sanitized = new Auth(auth.BranchPrintingCode, auth.UserName, string.Empty, string.Empty, false);
                Save(sanitized);
                File.WriteAllText(LegacyAuthPath, JsonConvert.SerializeObject(sanitized.ToStored(Protect)));
                auth.Token = string.Empty;
            }

            return auth;
        }

        private static string Protect(string value)
        {
            var bytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }

        private static string Unprotect(string value)
        {
            try
            {
                var bytes = ProtectedData.Unprotect(
                    Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
