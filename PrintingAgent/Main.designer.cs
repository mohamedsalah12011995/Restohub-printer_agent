namespace PrintingAgent
{
    partial class Main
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
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle1 = new System.Windows.Forms.DataGridViewCellStyle();
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle2 = new System.Windows.Forms.DataGridViewCellStyle();
            System.Windows.Forms.DataGridViewCellStyle dataGridViewCellStyle3 = new System.Windows.Forms.DataGridViewCellStyle();
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Main));
            this.BOTPL = new System.Windows.Forms.Panel();
            this.label1 = new System.Windows.Forms.Label();
            this.statusLb2 = new System.Windows.Forms.Label();
            this.statusLb = new System.Windows.Forms.Label();
            this.CONNECTT = new ReaLTaiizor.Controls.MetroTile();
            this.MESSAGET = new ReaLTaiizor.Controls.MetroTile();
            this.usernameLb = new ReaLTaiizor.Controls.LinkLabelEdit();
            this.BOTPLSR = new ReaLTaiizor.Controls.LostSeparator();
            this.FILLPL = new System.Windows.Forms.Panel();
            this.dgv1 = new ReaLTaiizor.Controls.PoisonDataGridView();
            this.TOPSR = new ReaLTaiizor.Controls.AirSeparator();
            this.BOTSR = new ReaLTaiizor.Controls.AirSeparator();
            this.TOPPL = new System.Windows.Forms.Panel();
            this.button1 = new System.Windows.Forms.Button();
            this.panel4 = new ReaLTaiizor.Controls.Panel();
            this.btnStop = new ReaLTaiizor.Controls.PoisonTile();
            this.panel3 = new ReaLTaiizor.Controls.Panel();
            this.btnPause = new ReaLTaiizor.Controls.PoisonTile();
            this.btnContinue = new ReaLTaiizor.Controls.PoisonTile();
            this.panel2 = new ReaLTaiizor.Controls.Panel();
            this.btnStart = new ReaLTaiizor.Controls.PoisonTile();
            this.MINIMIZEB = new ReaLTaiizor.Controls.RoyalButton();
            this.CLOSEB = new ReaLTaiizor.Controls.RoyalButton();
            this.PROTECTPB = new System.Windows.Forms.PictureBox();
            this.Time = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.Message = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.Order = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.Printer = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.CreatedDate = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.BOTPL.SuspendLayout();
            this.FILLPL.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dgv1)).BeginInit();
            this.TOPPL.SuspendLayout();
            this.panel4.SuspendLayout();
            this.panel3.SuspendLayout();
            this.panel2.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.PROTECTPB)).BeginInit();
            this.SuspendLayout();
            // 
            // BOTPL
            // 
            this.BOTPL.BackColor = System.Drawing.Color.White;
            this.BOTPL.Controls.Add(this.label1);
            this.BOTPL.Controls.Add(this.statusLb2);
            this.BOTPL.Controls.Add(this.statusLb);
            this.BOTPL.Controls.Add(this.CONNECTT);
            this.BOTPL.Controls.Add(this.MESSAGET);
            this.BOTPL.Controls.Add(this.usernameLb);
            this.BOTPL.Controls.Add(this.BOTPLSR);
            this.BOTPL.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.BOTPL.Location = new System.Drawing.Point(0, 649);
            this.BOTPL.Margin = new System.Windows.Forms.Padding(0);
            this.BOTPL.Name = "BOTPL";
            this.BOTPL.Size = new System.Drawing.Size(1007, 32);
            this.BOTPL.TabIndex = 0;
            // 
            // label1
            // 
            this.label1.AutoSize = true;
            this.label1.Location = new System.Drawing.Point(86, 10);
            this.label1.Name = "label1";
            this.label1.Size = new System.Drawing.Size(46, 13);
            this.label1.TabIndex = 14;
            this.label1.Text = "Status : ";
            // 
            // statusLb2
            // 
            this.statusLb2.AutoSize = true;
            this.statusLb2.Location = new System.Drawing.Point(478, 10);
            this.statusLb2.Name = "statusLb2";
            this.statusLb2.Size = new System.Drawing.Size(0, 13);
            this.statusLb2.TabIndex = 12;
            // 
            // statusLb
            // 
            this.statusLb.AutoSize = true;
            this.statusLb.Location = new System.Drawing.Point(142, 11);
            this.statusLb.Name = "statusLb";
            this.statusLb.Size = new System.Drawing.Size(0, 13);
            this.statusLb.TabIndex = 11;
            // 
            // CONNECTT
            // 
            this.CONNECTT.BackgroundImage = global::PrintingAgent.Properties.Resources.Connect;
            this.CONNECTT.DisabledBackColor = System.Drawing.Color.FromArgb(((int)(((byte)(204)))), ((int)(((byte)(204)))), ((int)(((byte)(204)))));
            this.CONNECTT.DisabledBorderColor = System.Drawing.Color.FromArgb(((int)(((byte)(155)))), ((int)(((byte)(155)))), ((int)(((byte)(155)))));
            this.CONNECTT.DisabledForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(136)))), ((int)(((byte)(136)))), ((int)(((byte)(136)))));
            this.CONNECTT.Font = new System.Drawing.Font("Microsoft Sans Serif", 10F);
            this.CONNECTT.HoverBorderColor = System.Drawing.Color.Transparent;
            this.CONNECTT.HoverColor = System.Drawing.Color.FromArgb(((int)(((byte)(111)))), ((int)(((byte)(111)))), ((int)(((byte)(111)))));
            this.CONNECTT.HoverTextColor = System.Drawing.Color.White;
            this.CONNECTT.IsDerivedStyle = true;
            this.CONNECTT.Location = new System.Drawing.Point(44, 8);
            this.CONNECTT.Name = "CONNECTT";
            this.CONNECTT.NormalBorderColor = System.Drawing.Color.FromArgb(((int)(((byte)(65)))), ((int)(((byte)(177)))), ((int)(((byte)(225)))));
            this.CONNECTT.NormalColor = System.Drawing.Color.FromArgb(((int)(((byte)(65)))), ((int)(((byte)(177)))), ((int)(((byte)(225)))));
            this.CONNECTT.NormalTextColor = System.Drawing.Color.White;
            this.CONNECTT.PressBorderColor = System.Drawing.Color.Transparent;
            this.CONNECTT.PressColor = System.Drawing.Color.FromArgb(((int)(((byte)(222)))), ((int)(((byte)(222)))), ((int)(((byte)(222)))));
            this.CONNECTT.PressTextColor = System.Drawing.Color.White;
            this.CONNECTT.Size = new System.Drawing.Size(16, 16);
            this.CONNECTT.Style = ReaLTaiizor.Enum.Metro.Style.Custom;
            this.CONNECTT.StyleManager = null;
            this.CONNECTT.TabIndex = 8;
            this.CONNECTT.ThemeAuthor = "Taiizor";
            this.CONNECTT.ThemeName = "MetroLight";
            this.CONNECTT.TileAlign = ReaLTaiizor.Enum.Metro.TileAlign.Topleft;
            this.CONNECTT.Click += new System.EventHandler(this.CONNECTT_Click);
            // 
            // MESSAGET
            // 
            this.MESSAGET.BackgroundImage = global::PrintingAgent.Properties.Resources.Message;
            this.MESSAGET.DisabledBackColor = System.Drawing.Color.FromArgb(((int)(((byte)(204)))), ((int)(((byte)(204)))), ((int)(((byte)(204)))));
            this.MESSAGET.DisabledBorderColor = System.Drawing.Color.FromArgb(((int)(((byte)(155)))), ((int)(((byte)(155)))), ((int)(((byte)(155)))));
            this.MESSAGET.DisabledForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(136)))), ((int)(((byte)(136)))), ((int)(((byte)(136)))));
            this.MESSAGET.Font = new System.Drawing.Font("Microsoft Sans Serif", 10F);
            this.MESSAGET.HoverBorderColor = System.Drawing.Color.Transparent;
            this.MESSAGET.HoverColor = System.Drawing.Color.FromArgb(((int)(((byte)(111)))), ((int)(((byte)(111)))), ((int)(((byte)(111)))));
            this.MESSAGET.HoverTextColor = System.Drawing.Color.White;
            this.MESSAGET.IsDerivedStyle = true;
            this.MESSAGET.Location = new System.Drawing.Point(15, 10);
            this.MESSAGET.Name = "MESSAGET";
            this.MESSAGET.NormalBorderColor = System.Drawing.Color.FromArgb(((int)(((byte)(65)))), ((int)(((byte)(177)))), ((int)(((byte)(225)))));
            this.MESSAGET.NormalColor = System.Drawing.Color.FromArgb(((int)(((byte)(65)))), ((int)(((byte)(177)))), ((int)(((byte)(225)))));
            this.MESSAGET.NormalTextColor = System.Drawing.Color.White;
            this.MESSAGET.PressBorderColor = System.Drawing.Color.Transparent;
            this.MESSAGET.PressColor = System.Drawing.Color.FromArgb(((int)(((byte)(222)))), ((int)(((byte)(222)))), ((int)(((byte)(222)))));
            this.MESSAGET.PressTextColor = System.Drawing.Color.White;
            this.MESSAGET.Size = new System.Drawing.Size(16, 13);
            this.MESSAGET.Style = ReaLTaiizor.Enum.Metro.Style.Custom;
            this.MESSAGET.StyleManager = null;
            this.MESSAGET.TabIndex = 1;
            this.MESSAGET.ThemeAuthor = "Taiizor";
            this.MESSAGET.ThemeName = "MetroLight";
            this.MESSAGET.TileAlign = ReaLTaiizor.Enum.Metro.TileAlign.Topleft;
            this.MESSAGET.Click += new System.EventHandler(this.MESSAGET_Click);
            // 
            // usernameLb
            // 
            this.usernameLb.ActiveLinkColor = System.Drawing.Color.DarkGreen;
            this.usernameLb.BackColor = System.Drawing.Color.Transparent;
            this.usernameLb.Cursor = System.Windows.Forms.Cursors.Default;
            this.usernameLb.Dock = System.Windows.Forms.DockStyle.Right;
            this.usernameLb.Font = new System.Drawing.Font("Segoe UI", 9F);
            this.usernameLb.ImageAlign = System.Drawing.ContentAlignment.MiddleRight;
            this.usernameLb.LinkBehavior = System.Windows.Forms.LinkBehavior.NeverUnderline;
            this.usernameLb.LinkColor = System.Drawing.Color.SeaGreen;
            this.usernameLb.Location = new System.Drawing.Point(773, 0);
            this.usernameLb.Name = "usernameLb";
            this.usernameLb.Size = new System.Drawing.Size(234, 32);
            this.usernameLb.TabIndex = 4;
            this.usernameLb.TabStop = true;
            this.usernameLb.Text = "Username";
            this.usernameLb.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            this.usernameLb.VisitedLinkColor = System.Drawing.Color.FromArgb(((int)(((byte)(32)))), ((int)(((byte)(34)))), ((int)(((byte)(37)))));
            // 
            // BOTPLSR
            // 
            this.BOTPLSR.BackColor = System.Drawing.Color.White;
            this.BOTPLSR.ForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(224)))), ((int)(((byte)(224)))), ((int)(((byte)(224)))));
            this.BOTPLSR.Horizontal = false;
            this.BOTPLSR.Location = new System.Drawing.Point(73, 2);
            this.BOTPLSR.Margin = new System.Windows.Forms.Padding(0);
            this.BOTPLSR.Name = "BOTPLSR";
            this.BOTPLSR.Size = new System.Drawing.Size(10, 24);
            this.BOTPLSR.TabIndex = 3;
            this.BOTPLSR.Text = "lostSeparator1";
            // 
            // FILLPL
            // 
            this.FILLPL.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(246)))), ((int)(((byte)(246)))), ((int)(((byte)(246)))));
            this.FILLPL.BackgroundImageLayout = System.Windows.Forms.ImageLayout.None;
            this.FILLPL.Controls.Add(this.dgv1);
            this.FILLPL.Controls.Add(this.TOPSR);
            this.FILLPL.Controls.Add(this.BOTSR);
            this.FILLPL.Controls.Add(this.TOPPL);
            this.FILLPL.Controls.Add(this.BOTPL);
            this.FILLPL.Dock = System.Windows.Forms.DockStyle.Fill;
            this.FILLPL.Location = new System.Drawing.Point(1, 1);
            this.FILLPL.Margin = new System.Windows.Forms.Padding(0);
            this.FILLPL.Name = "FILLPL";
            this.FILLPL.Size = new System.Drawing.Size(1007, 681);
            this.FILLPL.TabIndex = 4;
            this.FILLPL.Paint += new System.Windows.Forms.PaintEventHandler(this.FILLPL_Paint);
            // 
            // dgv1
            // 
            this.dgv1.AllowUserToAddRows = false;
            this.dgv1.AllowUserToDeleteRows = false;
            this.dgv1.AllowUserToResizeRows = false;
            this.dgv1.BackgroundColor = System.Drawing.Color.FromArgb(((int)(((byte)(255)))), ((int)(((byte)(255)))), ((int)(((byte)(255)))));
            this.dgv1.BorderStyle = System.Windows.Forms.BorderStyle.None;
            this.dgv1.CellBorderStyle = System.Windows.Forms.DataGridViewCellBorderStyle.None;
            this.dgv1.ColumnHeadersBorderStyle = System.Windows.Forms.DataGridViewHeaderBorderStyle.None;
            dataGridViewCellStyle1.Alignment = System.Windows.Forms.DataGridViewContentAlignment.MiddleLeft;
            dataGridViewCellStyle1.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(0)))), ((int)(((byte)(174)))), ((int)(((byte)(219)))));
            dataGridViewCellStyle1.Font = new System.Drawing.Font("Segoe UI", 11F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Pixel);
            dataGridViewCellStyle1.ForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(255)))), ((int)(((byte)(255)))), ((int)(((byte)(255)))));
            dataGridViewCellStyle1.SelectionBackColor = System.Drawing.Color.FromArgb(((int)(((byte)(0)))), ((int)(((byte)(198)))), ((int)(((byte)(247)))));
            dataGridViewCellStyle1.SelectionForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(17)))), ((int)(((byte)(17)))), ((int)(((byte)(17)))));
            dataGridViewCellStyle1.WrapMode = System.Windows.Forms.DataGridViewTriState.True;
            this.dgv1.ColumnHeadersDefaultCellStyle = dataGridViewCellStyle1;
            this.dgv1.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            this.dgv1.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] {
            this.Message,
            this.Order,
            this.Printer,
            this.CreatedDate});
            dataGridViewCellStyle2.Alignment = System.Windows.Forms.DataGridViewContentAlignment.MiddleLeft;
            dataGridViewCellStyle2.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(255)))), ((int)(((byte)(255)))), ((int)(((byte)(255)))));
            dataGridViewCellStyle2.Font = new System.Drawing.Font("Segoe UI", 11F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Pixel);
            dataGridViewCellStyle2.ForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(136)))), ((int)(((byte)(136)))), ((int)(((byte)(136)))));
            dataGridViewCellStyle2.SelectionBackColor = System.Drawing.Color.FromArgb(((int)(((byte)(0)))), ((int)(((byte)(198)))), ((int)(((byte)(247)))));
            dataGridViewCellStyle2.SelectionForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(17)))), ((int)(((byte)(17)))), ((int)(((byte)(17)))));
            dataGridViewCellStyle2.WrapMode = System.Windows.Forms.DataGridViewTriState.False;
            this.dgv1.DefaultCellStyle = dataGridViewCellStyle2;
            this.dgv1.EnableHeadersVisualStyles = false;
            this.dgv1.Font = new System.Drawing.Font("Segoe UI", 11F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Pixel);
            this.dgv1.GridColor = System.Drawing.Color.FromArgb(((int)(((byte)(255)))), ((int)(((byte)(255)))), ((int)(((byte)(255)))));
            this.dgv1.Location = new System.Drawing.Point(6, 149);
            this.dgv1.Name = "dgv1";
            this.dgv1.ReadOnly = true;
            this.dgv1.RowHeadersBorderStyle = System.Windows.Forms.DataGridViewHeaderBorderStyle.None;
            dataGridViewCellStyle3.Alignment = System.Windows.Forms.DataGridViewContentAlignment.MiddleLeft;
            dataGridViewCellStyle3.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(0)))), ((int)(((byte)(174)))), ((int)(((byte)(219)))));
            dataGridViewCellStyle3.Font = new System.Drawing.Font("Segoe UI", 11F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Pixel);
            dataGridViewCellStyle3.ForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(255)))), ((int)(((byte)(255)))), ((int)(((byte)(255)))));
            dataGridViewCellStyle3.SelectionBackColor = System.Drawing.Color.FromArgb(((int)(((byte)(0)))), ((int)(((byte)(198)))), ((int)(((byte)(247)))));
            dataGridViewCellStyle3.SelectionForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(17)))), ((int)(((byte)(17)))), ((int)(((byte)(17)))));
            dataGridViewCellStyle3.WrapMode = System.Windows.Forms.DataGridViewTriState.True;
            this.dgv1.RowHeadersDefaultCellStyle = dataGridViewCellStyle3;
            this.dgv1.RowHeadersWidthSizeMode = System.Windows.Forms.DataGridViewRowHeadersWidthSizeMode.DisableResizing;
            this.dgv1.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.FullRowSelect;
            this.dgv1.Size = new System.Drawing.Size(996, 499);
            this.dgv1.TabIndex = 6;
            // 
            // TOPSR
            // 
            this.TOPSR.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(186)))), ((int)(((byte)(192)))), ((int)(((byte)(193)))));
            this.TOPSR.Colors = new ReaLTaiizor.Util.BloomAir[0];
            this.TOPSR.Customization = "";
            this.TOPSR.Dock = System.Windows.Forms.DockStyle.Top;
            this.TOPSR.Font = new System.Drawing.Font("Verdana", 8F);
            this.TOPSR.Image = null;
            this.TOPSR.Location = new System.Drawing.Point(0, 0);
            this.TOPSR.Margin = new System.Windows.Forms.Padding(0);
            this.TOPSR.Name = "TOPSR";
            this.TOPSR.NoRounding = false;
            this.TOPSR.Size = new System.Drawing.Size(1007, 1);
            this.TOPSR.TabIndex = 5;
            this.TOPSR.Text = "airSeparator1";
            this.TOPSR.Transparent = false;
            // 
            // BOTSR
            // 
            this.BOTSR.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(186)))), ((int)(((byte)(192)))), ((int)(((byte)(193)))));
            this.BOTSR.Colors = new ReaLTaiizor.Util.BloomAir[0];
            this.BOTSR.Customization = "";
            this.BOTSR.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.BOTSR.Font = new System.Drawing.Font("Verdana", 8F);
            this.BOTSR.Image = null;
            this.BOTSR.Location = new System.Drawing.Point(0, 648);
            this.BOTSR.Margin = new System.Windows.Forms.Padding(0);
            this.BOTSR.Name = "BOTSR";
            this.BOTSR.NoRounding = false;
            this.BOTSR.Size = new System.Drawing.Size(1007, 1);
            this.BOTSR.TabIndex = 3;
            this.BOTSR.Text = "BOTSR";
            this.BOTSR.Transparent = false;
            // 
            // TOPPL
            // 
            this.TOPPL.BackColor = System.Drawing.Color.White;
            this.TOPPL.BackgroundImage = global::PrintingAgent.Properties.Resources.TOPBG;
            this.TOPPL.BackgroundImageLayout = System.Windows.Forms.ImageLayout.None;
            this.TOPPL.Controls.Add(this.button1);
            this.TOPPL.Controls.Add(this.panel4);
            this.TOPPL.Controls.Add(this.panel3);
            this.TOPPL.Controls.Add(this.panel2);
            this.TOPPL.Controls.Add(this.MINIMIZEB);
            this.TOPPL.Controls.Add(this.CLOSEB);
            this.TOPPL.Controls.Add(this.PROTECTPB);
            this.TOPPL.Location = new System.Drawing.Point(6, 6);
            this.TOPPL.Margin = new System.Windows.Forms.Padding(0);
            this.TOPPL.Name = "TOPPL";
            this.TOPPL.Size = new System.Drawing.Size(996, 140);
            this.TOPPL.TabIndex = 1;
            this.TOPPL.MouseDown += new System.Windows.Forms.MouseEventHandler(this.MOVE_MouseDown);
            // 
            // button1
            // 
            this.button1.Location = new System.Drawing.Point(846, 58);
            this.button1.Name = "button1";
            this.button1.Size = new System.Drawing.Size(103, 63);
            this.button1.TabIndex = 18;
            this.button1.Text = "Test";
            this.button1.UseVisualStyleBackColor = true;
            this.button1.Click += new System.EventHandler(this.button1_Click);
            // 
            // panel4
            // 
            this.panel4.BackColor = System.Drawing.Color.Silver;
            this.panel4.Controls.Add(this.btnStop);
            this.panel4.EdgeColor = System.Drawing.Color.Silver;
            this.panel4.ForeColor = System.Drawing.SystemColors.ButtonFace;
            this.panel4.Location = new System.Drawing.Point(607, 15);
            this.panel4.Name = "panel4";
            this.panel4.Padding = new System.Windows.Forms.Padding(5);
            this.panel4.Size = new System.Drawing.Size(166, 109);
            this.panel4.SmoothingType = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            this.panel4.TabIndex = 17;
            this.panel4.Text = "panel4";
            // 
            // btnStop
            // 
            this.btnStop.ActiveControl = null;
            this.btnStop.BackColor = System.Drawing.Color.White;
            this.btnStop.Cursor = System.Windows.Forms.Cursors.Hand;
            this.btnStop.ForeColor = System.Drawing.Color.DarkSlateBlue;
            this.btnStop.Location = new System.Drawing.Point(1, 1);
            this.btnStop.Name = "btnStop";
            this.btnStop.Size = new System.Drawing.Size(164, 107);
            this.btnStop.Style = ReaLTaiizor.Enum.Poison.ColorStyle.White;
            this.btnStop.TabIndex = 8;
            this.btnStop.Text = "Stop";
            this.btnStop.TextAlign = System.Drawing.ContentAlignment.BottomCenter;
            this.btnStop.TileImage = global::PrintingAgent.Properties.Resources.stop;
            this.btnStop.TileImageAlign = System.Drawing.ContentAlignment.MiddleCenter;
            this.btnStop.TileTextFontWeight = ReaLTaiizor.Extension.Poison.PoisonTileTextWeight.Bold;
            this.btnStop.UseCustomBackColor = true;
            this.btnStop.UseCustomForeColor = true;
            this.btnStop.UseSelectable = true;
            this.btnStop.UseStyleColors = true;
            this.btnStop.UseTileImage = true;
            this.btnStop.Click += new System.EventHandler(this.btnStop_Click);
            // 
            // panel3
            // 
            this.panel3.BackColor = System.Drawing.Color.Silver;
            this.panel3.Controls.Add(this.btnPause);
            this.panel3.Controls.Add(this.btnContinue);
            this.panel3.EdgeColor = System.Drawing.Color.Silver;
            this.panel3.ForeColor = System.Drawing.SystemColors.ButtonFace;
            this.panel3.Location = new System.Drawing.Point(435, 14);
            this.panel3.Name = "panel3";
            this.panel3.Padding = new System.Windows.Forms.Padding(5);
            this.panel3.Size = new System.Drawing.Size(166, 109);
            this.panel3.SmoothingType = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            this.panel3.TabIndex = 17;
            this.panel3.Text = "panel3";
            // 
            // btnPause
            // 
            this.btnPause.ActiveControl = null;
            this.btnPause.BackColor = System.Drawing.Color.White;
            this.btnPause.Cursor = System.Windows.Forms.Cursors.Hand;
            this.btnPause.ForeColor = System.Drawing.Color.DarkSlateBlue;
            this.btnPause.Location = new System.Drawing.Point(1, 2);
            this.btnPause.Name = "btnPause";
            this.btnPause.Size = new System.Drawing.Size(164, 106);
            this.btnPause.Style = ReaLTaiizor.Enum.Poison.ColorStyle.White;
            this.btnPause.TabIndex = 18;
            this.btnPause.Text = "Pause";
            this.btnPause.TextAlign = System.Drawing.ContentAlignment.BottomCenter;
            this.btnPause.TileImage = global::PrintingAgent.Properties.Resources.pause;
            this.btnPause.TileImageAlign = System.Drawing.ContentAlignment.MiddleCenter;
            this.btnPause.TileTextFontWeight = ReaLTaiizor.Extension.Poison.PoisonTileTextWeight.Bold;
            this.btnPause.UseCustomBackColor = true;
            this.btnPause.UseCustomForeColor = true;
            this.btnPause.UseSelectable = true;
            this.btnPause.UseStyleColors = true;
            this.btnPause.UseTileImage = true;
            this.btnPause.Click += new System.EventHandler(this.btnPause_Click);
            // 
            // btnContinue
            // 
            this.btnContinue.ActiveControl = null;
            this.btnContinue.BackColor = System.Drawing.Color.White;
            this.btnContinue.Cursor = System.Windows.Forms.Cursors.Hand;
            this.btnContinue.ForeColor = System.Drawing.Color.DarkSlateBlue;
            this.btnContinue.Location = new System.Drawing.Point(1, 1);
            this.btnContinue.Name = "btnContinue";
            this.btnContinue.Size = new System.Drawing.Size(164, 107);
            this.btnContinue.Style = ReaLTaiizor.Enum.Poison.ColorStyle.White;
            this.btnContinue.TabIndex = 8;
            this.btnContinue.Text = "Continue";
            this.btnContinue.TextAlign = System.Drawing.ContentAlignment.BottomCenter;
            this.btnContinue.TileImage = global::PrintingAgent.Properties.Resources.play;
            this.btnContinue.TileImageAlign = System.Drawing.ContentAlignment.MiddleCenter;
            this.btnContinue.TileTextFontWeight = ReaLTaiizor.Extension.Poison.PoisonTileTextWeight.Bold;
            this.btnContinue.UseCustomBackColor = true;
            this.btnContinue.UseCustomForeColor = true;
            this.btnContinue.UseSelectable = true;
            this.btnContinue.UseStyleColors = true;
            this.btnContinue.UseTileImage = true;
            this.btnContinue.Click += new System.EventHandler(this.btnContinue_Click);
            // 
            // panel2
            // 
            this.panel2.BackColor = System.Drawing.Color.Silver;
            this.panel2.Controls.Add(this.btnStart);
            this.panel2.EdgeColor = System.Drawing.Color.Silver;
            this.panel2.ForeColor = System.Drawing.SystemColors.ButtonFace;
            this.panel2.Location = new System.Drawing.Point(263, 13);
            this.panel2.Name = "panel2";
            this.panel2.Padding = new System.Windows.Forms.Padding(5);
            this.panel2.Size = new System.Drawing.Size(166, 109);
            this.panel2.SmoothingType = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            this.panel2.TabIndex = 16;
            this.panel2.Text = "panel2";
            // 
            // btnStart
            // 
            this.btnStart.ActiveControl = null;
            this.btnStart.BackColor = System.Drawing.Color.White;
            this.btnStart.Cursor = System.Windows.Forms.Cursors.Hand;
            this.btnStart.ForeColor = System.Drawing.Color.DarkSlateBlue;
            this.btnStart.Location = new System.Drawing.Point(1, 1);
            this.btnStart.Name = "btnStart";
            this.btnStart.Size = new System.Drawing.Size(164, 107);
            this.btnStart.Style = ReaLTaiizor.Enum.Poison.ColorStyle.White;
            this.btnStart.TabIndex = 8;
            this.btnStart.Text = "Start";
            this.btnStart.TextAlign = System.Drawing.ContentAlignment.BottomCenter;
            this.btnStart.TileImage = global::PrintingAgent.Properties.Resources.play;
            this.btnStart.TileImageAlign = System.Drawing.ContentAlignment.MiddleCenter;
            this.btnStart.TileTextFontWeight = ReaLTaiizor.Extension.Poison.PoisonTileTextWeight.Bold;
            this.btnStart.UseCustomBackColor = true;
            this.btnStart.UseCustomForeColor = true;
            this.btnStart.UseSelectable = true;
            this.btnStart.UseStyleColors = true;
            this.btnStart.UseTileImage = true;
            this.btnStart.Click += new System.EventHandler(this.BtnStart_Click);
            // 
            // MINIMIZEB
            // 
            this.MINIMIZEB.BackColor = System.Drawing.Color.White;
            this.MINIMIZEB.BorderColor = System.Drawing.Color.FromArgb(((int)(((byte)(180)))), ((int)(((byte)(180)))), ((int)(((byte)(180)))));
            this.MINIMIZEB.BorderThickness = 3;
            this.MINIMIZEB.Cursor = System.Windows.Forms.Cursors.Hand;
            this.MINIMIZEB.DrawBorder = false;
            this.MINIMIZEB.ForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(31)))), ((int)(((byte)(31)))), ((int)(((byte)(31)))));
            this.MINIMIZEB.HotTrackColor = System.Drawing.Color.FromArgb(((int)(((byte)(221)))), ((int)(((byte)(221)))), ((int)(((byte)(221)))));
            this.MINIMIZEB.Image = global::PrintingAgent.Properties.Resources.Minimize;
            this.MINIMIZEB.LayoutFlags = ReaLTaiizor.Util.RoyalLayoutFlags.ImageOnly;
            this.MINIMIZEB.Location = new System.Drawing.Point(926, 1);
            this.MINIMIZEB.Margin = new System.Windows.Forms.Padding(0);
            this.MINIMIZEB.Name = "MINIMIZEB";
            this.MINIMIZEB.PressedColor = System.Drawing.Color.FromArgb(((int)(((byte)(200)))), ((int)(((byte)(200)))), ((int)(((byte)(200)))));
            this.MINIMIZEB.PressedForeColor = System.Drawing.Color.White;
            this.MINIMIZEB.Size = new System.Drawing.Size(33, 30);
            this.MINIMIZEB.TabIndex = 14;
            this.MINIMIZEB.Text = "royalButton2";
            this.MINIMIZEB.Click += new System.EventHandler(this.MINIMIZEB_Click);
            // 
            // CLOSEB
            // 
            this.CLOSEB.BackColor = System.Drawing.Color.White;
            this.CLOSEB.BorderColor = System.Drawing.Color.FromArgb(((int)(((byte)(180)))), ((int)(((byte)(180)))), ((int)(((byte)(180)))));
            this.CLOSEB.BorderThickness = 3;
            this.CLOSEB.Cursor = System.Windows.Forms.Cursors.Hand;
            this.CLOSEB.DrawBorder = false;
            this.CLOSEB.ForeColor = System.Drawing.Color.FromArgb(((int)(((byte)(31)))), ((int)(((byte)(31)))), ((int)(((byte)(31)))));
            this.CLOSEB.HotTrackColor = System.Drawing.Color.Crimson;
            this.CLOSEB.Image = global::PrintingAgent.Properties.Resources.Close;
            this.CLOSEB.LayoutFlags = ReaLTaiizor.Util.RoyalLayoutFlags.ImageOnly;
            this.CLOSEB.Location = new System.Drawing.Point(959, 1);
            this.CLOSEB.Margin = new System.Windows.Forms.Padding(0);
            this.CLOSEB.Name = "CLOSEB";
            this.CLOSEB.PressedColor = System.Drawing.Color.Firebrick;
            this.CLOSEB.PressedForeColor = System.Drawing.Color.White;
            this.CLOSEB.Size = new System.Drawing.Size(33, 30);
            this.CLOSEB.TabIndex = 13;
            this.CLOSEB.Text = "royalButton1";
            this.CLOSEB.Click += new System.EventHandler(this.CLOSEB_Click);
            // 
            // PROTECTPB
            // 
            this.PROTECTPB.BackColor = System.Drawing.Color.Transparent;
            this.PROTECTPB.BackgroundImageLayout = System.Windows.Forms.ImageLayout.None;
            this.PROTECTPB.Image = ((System.Drawing.Image)(resources.GetObject("PROTECTPB.Image")));
            this.PROTECTPB.Location = new System.Drawing.Point(9, 16);
            this.PROTECTPB.Name = "PROTECTPB";
            this.PROTECTPB.Size = new System.Drawing.Size(117, 108);
            this.PROTECTPB.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            this.PROTECTPB.TabIndex = 9;
            this.PROTECTPB.TabStop = false;
            this.PROTECTPB.MouseDown += new System.Windows.Forms.MouseEventHandler(this.MOVE_MouseDown);
            // 
            // Time
            // 
            this.Time.HeaderText = "Time";
            this.Time.Name = "Time";
            // 
            // Message
            // 
            this.Message.HeaderText = "Message";
            this.Message.Name = "Message";
            this.Message.ReadOnly = true;
            this.Message.Width = 200;
            // 
            // Order
            // 
            this.Order.HeaderText = "OrderId";
            this.Order.Name = "Order";
            this.Order.ReadOnly = true;
            // 
            // Printer
            // 
            this.Printer.HeaderText = "Printer Or Phone";
            this.Printer.Name = "Printer";
            this.Printer.ReadOnly = true;
            this.Printer.Width = 200;
            // 
            // CreatedDate
            // 
            this.CreatedDate.HeaderText = "CreatedDate";
            this.CreatedDate.Name = "CreatedDate";
            this.CreatedDate.ReadOnly = true;
            // 
            // Main
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
            this.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(186)))), ((int)(((byte)(192)))), ((int)(((byte)(193)))));
            this.BackgroundImageLayout = System.Windows.Forms.ImageLayout.None;
            this.ClientSize = new System.Drawing.Size(1009, 683);
            this.Controls.Add(this.FILLPL);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
            this.Margin = new System.Windows.Forms.Padding(2);
            this.MaximizeBox = false;
            this.Name = "Main";
            this.Padding = new System.Windows.Forms.Padding(1);
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "PrintingAgent";
            this.Load += new System.EventHandler(this.Main_Load);
            this.BOTPL.ResumeLayout(false);
            this.BOTPL.PerformLayout();
            this.FILLPL.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.dgv1)).EndInit();
            this.TOPPL.ResumeLayout(false);
            this.panel4.ResumeLayout(false);
            this.panel3.ResumeLayout(false);
            this.panel2.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.PROTECTPB)).EndInit();
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.Panel BOTPL;
        private ReaLTaiizor.Controls.LostSeparator BOTPLSR;
        private System.Windows.Forms.Panel FILLPL;
        private ReaLTaiizor.Controls.LinkLabelEdit usernameLb;
        private System.Windows.Forms.Panel TOPPL;
        private ReaLTaiizor.Controls.MetroTile MESSAGET;
        private ReaLTaiizor.Controls.MetroTile CONNECTT;
        private ReaLTaiizor.Controls.AirSeparator BOTSR;
        private System.Windows.Forms.PictureBox PROTECTPB;
        private ReaLTaiizor.Controls.AirSeparator TOPSR;
        private ReaLTaiizor.Controls.RoyalButton CLOSEB;
        private ReaLTaiizor.Controls.RoyalButton MINIMIZEB;
        private ReaLTaiizor.Controls.Panel panel4;
        private ReaLTaiizor.Controls.PoisonTile btnStop;
        private ReaLTaiizor.Controls.Panel panel3;
        private ReaLTaiizor.Controls.PoisonTile btnContinue;
        private ReaLTaiizor.Controls.PoisonTile btnPause;
        private System.Windows.Forms.Label statusLb;
        private System.Windows.Forms.Label statusLb2;
        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.DataGridViewTextBoxColumn orderId;
        private System.Windows.Forms.DataGridViewTextBoxColumn Time;
        private ReaLTaiizor.Controls.Panel panel2;
        private ReaLTaiizor.Controls.PoisonTile btnStart;
        private System.Windows.Forms.Button button1;
        public ReaLTaiizor.Controls.PoisonDataGridView dgv1;
        private System.Windows.Forms.DataGridViewTextBoxColumn Message;
        private System.Windows.Forms.DataGridViewTextBoxColumn Order;
        private System.Windows.Forms.DataGridViewTextBoxColumn Printer;
        private System.Windows.Forms.DataGridViewTextBoxColumn CreatedDate;
    }
}