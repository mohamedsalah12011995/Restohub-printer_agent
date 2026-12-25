
using Newtonsoft.Json;
using PrintingAgent.Models;
using System;
using System.IO;
using System.Windows.Forms;

namespace PrintingAgent
{
    public partial class Login : Form
    {
        public Login()
        {
            InitializeComponent();
        }


        private async void button1_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(BranchPrintingCodeTxt.Text) ||
                string.IsNullOrWhiteSpace(usernameTxt.Text) ||
                string.IsNullOrWhiteSpace(passTxt.Text))
            {
                MessageBox.Show("Please enter all fields.");
                return;
            }

            try
            {
                var url = Main.Setting.ServerURL + Main.Setting.AuthAPI;

                var responseJson = await HttpHelper.Post(url, new
                {
                    printingCode = BranchPrintingCodeTxt.Text,
                    email = usernameTxt.Text,
                    password = passTxt.Text
                });

                var apiRes = JsonConvert.DeserializeObject<ApiResult>(responseJson);

                if (apiRes?.Header?.Success == true)
                {
                    if (!AuthTokenParser.TryExtract(apiRes.Data, out var token))
                    {
                        MessageBox.Show("Login response did not contain a valid token.");
                        return;
                    }

                    SaveAuth(token);

                  //  MessageBox.Show("Login Successful");

                    this.Close();
                }
                else
                {
                    MessageBox.Show(apiRes?.Header?.Message ?? "Login failed");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        private void SaveAuth(string token)
        {
            try
            {
                Main.auth = new Auth(
                    BranchPrintingCodeTxt.Text,
                    usernameTxt.Text,
                    passTxt.Text,token,
                    true);

                var path = Path.Combine(Environment.CurrentDirectory, "AppAuth.json");

                using StreamWriter sw = new StreamWriter(path);
                using JsonWriter writer = new JsonTextWriter(sw);

                JsonSerializer serializer = new JsonSerializer();
                serializer.Serialize(writer, Main.auth);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to save auth: " + ex.Message);
            }
        }

        private void Login_Load(object sender, EventArgs e)
        {
            GetAuthSavedSettings();
            BranchPrintingCodeTxt.Text = Main.auth.BranchPrintingCode;
            usernameTxt.Text = Main.auth.UserName;
            passTxt.Text = Main.auth.Password;


        }

        public void GetAuthSavedSettings()
        {
            try
            {

                string[] file = Directory.GetFiles(@"" + $"{Environment.CurrentDirectory}/", "AppAuth.json", SearchOption.TopDirectoryOnly);

                if (file.Length > 0)
                {
                    Main.auth = JsonConvert.DeserializeObject<Auth>(File.ReadAllText(file[0]));
                    Main.auth.IsAuth = false;
                   // Main.auth.Password = "";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);

            }
        }


        private void royalButton1_Click(object sender, EventArgs e)
        {
            Application.Exit();
            Environment.Exit(1);
        }
    }
}
