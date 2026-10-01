using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public class Auth
    {
        public string BranchPrintingCode;
        public string UserName;
        public string Password;
        public bool IsAuth;
        public string Token;

        public Auth(string branchPrintingCode, string userName, string password,string token, bool isAuth)
        {
            BranchPrintingCode = branchPrintingCode; UserName = userName; Password = password; Token = token; IsAuth = isAuth;
        }
    }
}
