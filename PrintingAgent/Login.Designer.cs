
namespace PrintingAgent
{
    partial class Login
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Login));
            this.label1 = new System.Windows.Forms.Label();
            this.label2 = new System.Windows.Forms.Label();
            this.label3 = new System.Windows.Forms.Label();
            this.BranchPrintingCodeTxt = new System.Windows.Forms.TextBox();
            this.usernameTxt = new System.Windows.Forms.TextBox();
            this.passTxt = new System.Windows.Forms.TextBox();
            this.button1 = new System.Windows.Forms.Button();
            this.TOPPL = new System.Windows.Forms.Panel();
            this.royalButton1 = new ReaLTaiizor.Controls.RoyalButton();
            this.pictureBox1 = new System.Windows.Forms.PictureBox();
            this.TOPPL.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.pictureBox1)).BeginInit();
            this.SuspendLayout();
            // 
            // label1
            // 
            this.label1.AutoSize = true;
            this.label1.Location = new System.Drawing.Point(8, 98);
            this.label1.Name = "label1";
            this.label1.Size = new System.Drawing.Size(113, 13);
            this.label1.TabIndex = 0;
            this.label1.Text = "Branch Printing Code :";
            // 
            // label2
            // 
            this.label2.AutoSize = true;
            this.label2.Location = new System.Drawing.Point(36, 143);
            this.label2.Name = "label2";
            this.label2.Size = new System.Drawing.Size(38, 13);
            this.label2.TabIndex = 1;
            this.label2.Text = "Email :";
            // 
            // label3
            // 
            this.label3.AutoSize = true;
            this.label3.Location = new System.Drawing.Point(28, 191);
            this.label3.Name = "label3";
            this.label3.Size = new System.Drawing.Size(59, 13);
            this.label3.TabIndex = 2;
            this.label3.Text = "Password :";
            // 
            // BranchPrintingCodeTxt
            // 
            this.BranchPrintingCodeTxt.Location = new System.Drawing.Point(127, 95);
            this.BranchPrintingCodeTxt.Name = "BranchPrintingCodeTxt";
            this.BranchPrintingCodeTxt.Size = new System.Drawing.Size(253, 20);
            this.BranchPrintingCodeTxt.TabIndex = 3;
            // 
            // usernameTxt
            // 
            this.usernameTxt.Location = new System.Drawing.Point(127, 140);
            this.usernameTxt.Name = "usernameTxt";
            this.usernameTxt.Size = new System.Drawing.Size(253, 20);
            this.usernameTxt.TabIndex = 4;
            // 
            // passTxt
            // 
            this.passTxt.Location = new System.Drawing.Point(127, 188);
            this.passTxt.Name = "passTxt";
            this.passTxt.Size = new System.Drawing.Size(253, 20);
            this.passTxt.TabIndex = 5;
            // 
            // button1
            // 
            this.button1.Location = new System.Drawing.Point(127, 245);
            this.button1.Name = "button1";
            this.button1.Size = new System.Drawing.Size(253, 39);
            this.button1.TabIndex = 6;
            this.button1.Text = "Login";
            this.button1.UseVisualStyleBackColor = true;
            this.button1.Click += new System.EventHandler(this.button1_Click);
            // 
            // TOPPL
            // 
            this.TOPPL.BackColor = System.Drawing.Color.White;
            this.TOPPL.BackgroundImage = global::PrintingAgent.Properties.Resources.TOPBG;
            this.TOPPL.BackgroundImageLayout = System.Windows.Forms.ImageLayout.None;
            this.TOPPL.Controls.Add(this.royalButton1);
            this.TOPPL.Controls.Add(this.button1);
            this.TOPPL.Controls.Add(this.pictureBox1);
            this.TOPPL.Controls.Add(this.passTxt);
            this.TOPPL.Controls.Add(this.label1);
            this.TOPPL.Controls.Add(this.usernameTxt);
            this.TOPPL.Controls.Add(this.label2);
            this.TOPPL.Controls.Add(this.BranchPrintingCodeTxt);
            this.TOPPL.Controls.Add(this.label3);
            this.TOPPL.Location = new System.Drawing.Point(5, 5);
            this.TOPPL.Margin = new System.Windows.Forms.Padding(0);
            this.TOPPL.Name = "TOPPL";
            this.TOPPL.Size = new System.Drawing.Size(433, 331);
            this.TOPPL.TabIndex = 15;
            // 
            // royalButton1
            // 
            this.royalButton1.BackColor = System.Drawing.Color.White;
            this.royalButton1.BorderColor = System.Drawing.Color.FromArgb(((int)(((byte)(180)))), ((int)(((byte)(180)))), ((int)(((byte)(180)))));
            this.royalButton1.BorderThickness = 3;
            this.royalButton1.Cursor = System.Windows.Forms.Cursors.Hand;
            this.royalButton1.DrawBorder = false;
            this.royalButton1.ForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(31)))), ((int)(((byte)(31)))), ((int)(((byte)(31)))));
            this.royalButton1.HotTrackColor = System.Drawing.Color.Crimson;
            this.royalButton1.Image = global::PrintingAgent.Properties.Resources.Close;
            this.royalButton1.LayoutFlags = ReaLTaiizor.Util.RoyalLayoutFlags.ImageOnly;
            this.royalButton1.Location = new System.Drawing.Point(395, 4);
            this.royalButton1.Margin = new System.Windows.Forms.Padding(0);
            this.royalButton1.Name = "royalButton1";
            this.royalButton1.PressedColor = System.Drawing.Color.Firebrick;
            this.royalButton1.PressedForeColor = System.Drawing.Color.White;
            this.royalButton1.Size = new System.Drawing.Size(33, 30);
            this.royalButton1.TabIndex = 13;
            this.royalButton1.Text = "royalButton1";
            this.royalButton1.Click += new System.EventHandler(this.royalButton1_Click);
            // 
            // pictureBox1
            // 
            this.pictureBox1.BackColor = System.Drawing.Color.Transparent;
            this.pictureBox1.BackgroundImageLayout = System.Windows.Forms.ImageLayout.None;
            this.pictureBox1.Image = ((System.Drawing.Image)(resources.GetObject("pictureBox1.Image")));
            this.pictureBox1.Location = new System.Drawing.Point(7, 7);
            this.pictureBox1.Name = "pictureBox1";
            this.pictureBox1.Size = new System.Drawing.Size(77, 60);
            this.pictureBox1.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            this.pictureBox1.TabIndex = 9;
            this.pictureBox1.TabStop = false;
            // 
            // Login
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.BackColor = System.Drawing.Color.WhiteSmoke;
            this.ClientSize = new System.Drawing.Size(442, 341);
            this.Controls.Add(this.TOPPL);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
            this.Name = "Login";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "Login";
            this.Load += new System.EventHandler(this.Login_Load);
            this.TOPPL.ResumeLayout(false);
            this.TOPPL.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.pictureBox1)).EndInit();
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.Label label2;
        private System.Windows.Forms.Label label3;
        private System.Windows.Forms.TextBox BranchPrintingCodeTxt;
        private System.Windows.Forms.TextBox usernameTxt;
        private System.Windows.Forms.TextBox passTxt;
        private System.Windows.Forms.Button button1;
        private System.Windows.Forms.Panel TOPPL;
        private ReaLTaiizor.Controls.RoyalButton royalButton1;
        private System.Windows.Forms.PictureBox pictureBox1;
    }
}