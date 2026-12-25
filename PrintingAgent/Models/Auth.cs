using Newtonsoft.Json;
using System;

namespace PrintingAgent
{
    public class Auth
    {
        public string BranchPrintingCode;
        public string UserName;

        // Never persisted. Kept only for source compatibility with older call sites.
        [JsonIgnore]
        public string Password;

        public bool IsAuth;

        // Plain JWT exists only in memory; the persisted form is ProtectedToken.
        [JsonIgnore]
        public string Token;

        public string ProtectedToken;

        public Auth()
        {
            BranchPrintingCode = string.Empty;
            UserName = string.Empty;
            Password = string.Empty;
            Token = string.Empty;
            ProtectedToken = string.Empty;
        }

        public Auth(string branchPrintingCode, string userName, string password, string token, bool isAuth)
        {
            BranchPrintingCode = branchPrintingCode;
            UserName = userName;
            Password = string.Empty;
            Token = token;
            ProtectedToken = string.Empty;
            IsAuth = isAuth;
        }

        public Auth ToStored(Func<string, string> protect)
        {
            return new Auth
            {
                BranchPrintingCode = BranchPrintingCode,
                UserName = UserName,
                Password = string.Empty,
                Token = string.Empty,
                ProtectedToken = string.IsNullOrEmpty(Token) ? string.Empty : protect(Token),
                IsAuth = false
            };
        }

        public void RestoreToken(Func<string, string> unprotect)
        {
            Password = string.Empty;
            Token = string.IsNullOrEmpty(ProtectedToken) ? string.Empty : unprotect(ProtectedToken);
            IsAuth = false;
        }
    }
}
