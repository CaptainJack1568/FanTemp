using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.SystemServices;
using FanTemp.src.UI.Controls;
using FanTemp.src.UI.SettingsPage;

namespace FanTemp.src.UI
{
    public class SettingsForm : Form
    {
        private Settings _cfg; // Live Settings
        private Settings _draftCfg; // Draft Settings
        private UIController _ui;
        private MainForm _mainForm;
        
        private FlowLayoutPanel _pnlNavContainer; 
        private BufferedPanel _pnlContent; // 使用现有的 BufferedPanel
        private Panel _pnlBottom = null!;
        private FanReview? _review;
        
        // 缓存所有页面实例
        private Dictionary<string, SettingsPageBase> _pages = new Dictionary<string, SettingsPageBase>();
        private string _currentKey = "";
        internal bool ShowsFans => _currentKey == "Fans" && Visible && WindowState != FormWindowState.Minimized;
        internal bool ShowsSources => _currentKey == "System" && Visible && WindowState != FormWindowState.Minimized;
        internal void RefreshSources(FanReadings sample)
        {
            if (_pages["System"] is SystemHardwarPage page)
            {
                if (sample.Limits != null) HardwareCalibration.Accept(_draftCfg, sample.Limits);
                page.RefreshSources(sample.Sources);
            }
        }
        internal void RefreshFanSpeeds()
        {
            if (_pages.GetValueOrDefault("Fans") is FanPage page) page.RefreshSpeeds();
        }

        // 恢复 WS_EX_COMPOSITED 以防止闪烁，同时配合页面卸载机制解决卡顿
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return cp;
            }
        }

        public SettingsForm(Settings cfg, UIController ui, MainForm mainForm)
        { 
            _cfg = cfg; 
            _ui = ui; 
            _mainForm = mainForm;
            
            // ★★★ Draft 机制核心：创建深拷贝 ★★★
            _draftCfg = _cfg.DeepClone();
            FormClosed += (_, _) =>
            {
                foreach (var page in _pages.Values) page.Dispose();
            };
            
            InitializeComponent(); 
            
            // ★★★ 关键点 1：构造时就初始化所有页面 ★★★
            InitPages(); 
        }

        private void InitializeComponent()
        {
            UIUtils.ScaleFactor = this.DeviceDpi / 96f;

            this.FormBorderStyle = FormBorderStyle.Sizable;
            this.MaximizeBox = true;
            this.MinimizeBox = true;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Icon = Properties.Resources.AppIcon;
            this.Text = "FanTemp  ·  " + LanguageManager.T("Menu.SettingsPanel");
            this.Font = new Font("Microsoft YaHei UI", 9F);
            this.BackColor = UIColors.MainBg;
            this.ShowInTaskbar = true;

            // 侧边栏
            var pnlSidebar = new Panel { Dock = DockStyle.Left, Width = UIUtils.S(160), BackColor = UIColors.SidebarBg };
            
            _pnlNavContainer = new FlowLayoutPanel 
            { 
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, 
                Padding = UIUtils.S(new Padding(0, 20, 0, 0)), BackColor = UIColors.SidebarBg
            };
            
            var line = new Panel { Dock = DockStyle.Right, Width = 1, BackColor = UIColors.Border };
            pnlSidebar.Controls.Add(_pnlNavContainer);
            pnlSidebar.Controls.Add(line);
            this.Controls.Add(pnlSidebar);

            // 底部按钮
            var pnlBottom = _pnlBottom = new Panel { Dock = DockStyle.Bottom, Height = UIUtils.S(60), BackColor = UIColors.MainBg };
            pnlBottom.Paint += (s, e) => e.Graphics.DrawLine(new Pen(UIColors.Border), 0, 0, Width, 0);

            var flowBtns = new FlowLayoutPanel 
            { 
                Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, 
                Padding = UIUtils.S(new Padding(0, 14, 20, 0)), WrapContents = false, BackColor = Color.Transparent 
            };
            
            var btnOk = new LiteButton(LanguageManager.T("Menu.OK"), true);
            var btnCancel = new LiteButton(LanguageManager.T("Menu.Cancel"), false);
            var btnApply = new LiteButton(LanguageManager.T("Menu.Apply"), false);
            var btnReset = new LiteButton(LanguageManager.T("Menu.Reset"), false) { ForeColor = UIColors.TextWarn };
            foreach (var button in new[] { btnOk, btnCancel, btnApply, btnReset })
                button.Width = Math.Max(button.Width, TextRenderer.MeasureText(button.Text, button.Font).Width + UIUtils.S(16));

            btnOk.Click += (s, e) => ApplySettings(close: true);
            btnCancel.Click += (s, e) => { this.DialogResult = DialogResult.Cancel; this.Close(); };
            btnApply.Click += (s, e) => ApplySettings(close: false);
            
            btnReset.Click += (s, e) => 
            {
                if (MessageBox.Show(LanguageManager.T("Menu.ResetConfirm"), LanguageManager.T("Menu.Reset"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                {
                    try 
                    {
                        FanActions.Close();
                        Settings.GlobalBlockSave = true;
                        SettingsHelper.DeleteStoredSettings();
                        Application.Restart();
                        Environment.Exit(0);
                    }
                    catch (Exception ex) { Settings.GlobalBlockSave = false; MessageBox.Show(ex.Message); }
                }
            };

            flowBtns.Controls.Add(btnOk); flowBtns.Controls.Add(btnCancel); flowBtns.Controls.Add(btnApply); flowBtns.Controls.Add(btnReset);
            pnlBottom.Controls.Add(flowBtns);
            this.Controls.Add(pnlBottom);

            // 内容区 - 使用 LiteUI.cs 中定义的 BufferedPanel
            _pnlContent = new BufferedPanel { Dock = DockStyle.Fill, Padding = new Padding(0) };
            this.Controls.Add(_pnlContent);
            
            pnlSidebar.BringToFront(); 
            pnlBottom.SendToBack(); 
            _pnlContent.BringToFront();
        }

        private void InitPages()
        {
            _pnlNavContainer.Controls.Clear();
            _pages.Clear();
            
            // 注册所有页面
            AddNav("MainPanel", "🖥️ " + LanguageManager.T("Menu.MainFormSettings"), new MainPanelPage());
            AddNav("Taskbar", "➖ " + LanguageManager.T("Menu.TaskbarSettings"), new TaskbarPage());
            AddNav("Monitor", "📊 " + LanguageManager.T("Menu.MonitorItemDisplay"), new MonitorPage());
            AddNav("Threshold", "🔔 " + LanguageManager.T("Menu.Thresholds"), new ThresholdPage());
            AddNav("System", "⚙️ " + LanguageManager.T("Menu.SystemHardwar"), new SystemHardwarPage());
            AddNav("Fans", "🌡 " + LanguageManager.T("Fan.Title"), new FanPage());
            AddNav("Plugins", "🧩 " + LanguageManager.T("Menu.Plugins"), new PluginPage());

            // Reserve room for the longest translated title when selected (bold).
            var buttons = _pnlNavContainer.Controls.OfType<LiteNavBtn>().ToArray();
            using var bold = new Font(buttons[0].Font, FontStyle.Bold);
            int navWidth = Math.Max(UIUtils.S(150), buttons.Max(b => TextRenderer.MeasureText(b.Text, bold).Width) + UIUtils.S(16));
            foreach (var button in buttons) button.Width = navWidth;
            int sidebarWidth = navWidth + UIUtils.S(10);
            _pnlNavContainer.Parent!.Width = sidebarWidth;
            var workArea = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
            var minimum = SizeFromClientSize(new Size(sidebarWidth + UIUtils.S(638), UIUtils.S(430)));
            MinimumSize = new Size(Math.Min(minimum.Width, workArea.Width), Math.Min(minimum.Height, workArea.Height));
            if (!Visible)
                Size = new Size(Math.Min(sidebarWidth + UIUtils.S(660), workArea.Width), Math.Min(UIUtils.S(680), workArea.Height));
            _pnlNavContainer.PerformLayout();
            SwitchPage("MainPanel");
        }

        private void AddNav(string key, string text, SettingsPageBase page)
        {
            // ★★★ 关键点 2：将 Draft 传递给页面，而不是 Live Settings ★★★
            page.SetContext(_draftCfg, _mainForm, _ui);
            _pages[key] = page;
            var btn = new LiteNavBtn(text) { Tag = key };
            btn.Click += (s, e) => SwitchPage(key);
            _pnlNavContainer.Controls.Add(btn);
        }

        public void SwitchPage(string key)
        {
            if (_currentKey == key || _review != null) return;
            _currentKey = key;

            // 更新导航按钮状态
            _pnlNavContainer.SuspendLayout();
            foreach (Control c in _pnlNavContainer.Controls)
                if (c is LiteNavBtn b) b.IsActive = ((string)b.Tag == key);
            _pnlNavContainer.ResumeLayout();
            _pnlNavContainer.Refresh(); 
            Application.DoEvents();

            if (_pages.ContainsKey(key))
            {
                // ★★★ 核心修复开始 ★★★
                
                // 1. 挂起父容器布局：告诉系统“在我操作完之前，千万不要重绘”
                _pnlContent.SuspendLayout(); 
                
                try 
                {
                    _pnlContent.Controls.Clear();
                    var targetPage = _pages[key];
                    
                    // 2. 关键技：手动预设尺寸
                    // 在 Dock 生效前，先强制把它设为和父容器一样大。
                    // 这样即使 Layout 有微小延迟，肉眼看到的也是填满的状态。
                    targetPage.Size = _pnlContent.ClientSize; 
                    targetPage.Dock = DockStyle.Fill; // 双保险

                    _pnlContent.Controls.Add(targetPage);
                    targetPage.OnShow();
                }
                finally
                {
                    // 3. 恢复布局：此时控件大小已正确，系统一次性绘制最终画面
                    _pnlContent.ResumeLayout(); 
                }
                // ★★★ 核心修复结束 ★★★
            }
        }

        internal void ShowFanReview(FanSnapshot snapshot, Action accept)
        {
            var page = _pages[_currentKey];
            var review = _review = new FanReview(_cfg.Fans, _draftCfg.Fans, snapshot);
            void Finish(bool confirmed)
            {
                _review = null;
                _pnlContent.Controls.Remove(review);
                review.Dispose();
                _pnlBottom.Visible = true;
                _pnlNavContainer.Enabled = true;
                page.Visible = true;
                if (confirmed) accept();
            }
            review.BackButton.Click += (_, _) => Finish(false);
            review.ApplyButton.Click += (_, _) => Finish(true);
            _pnlNavContainer.Enabled = false;
            _pnlBottom.Visible = false;
            page.Visible = false;
            _pnlContent.Controls.Add(review);
            review.BackButton.Select();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_review != null && keyData == Keys.Escape)
            {
                _review.BackButton.PerformClick();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ApplySettings(bool close, byte[]? reviewed = null)
        {
            if (_review != null) return;
            if (_pages["System"] is SystemHardwarPage system && !system.CommitCalibration())
            {
                SwitchPage("System");
                system.FocusInvalidCalibration();
                return;
            }
            bool fansChanged = FanActions.Changed(_cfg, _draftCfg);
            bool Review(FanSnapshot snapshot, byte[] hash)
            {
                // Only the explicit button can resume this attempt. Validate against
                // a fresh snapshot before saving, even if the panel stayed open.
                if (reviewed != null && hash.AsSpan().SequenceEqual(reviewed)) return true;
                bool running = _cfg.Fans.Enabled;
                ShowFanReview(snapshot, () => ApplySettings(close, _cfg.Fans.Enabled == running ? hash : null));
                return false;
            }
            // Fan edits are already in the draft. Defer all other pages' save
            // actions until the review is complete, so Back has no side effects.
            if (fansChanged && !FanActions.Confirm(this, _draftCfg, Review)) return;

            bool oldAutoStart = _cfg.AutoStart;
            string oldLanguage = _cfg.Language;

            // 保存逻辑顺序优化
            foreach (var kv in _pages) 
            {
                if (kv.Key != "Monitor") kv.Value.Save(); 
            }
            
            if (_pages.ContainsKey("Monitor")) 
            {
                _pages["Monitor"].Save();
            }
            
            // ★★★ Draft 机制核心：提交事务 ★★★
            // 1. 全局校验 (防止全隐藏死锁)
            bool noInteractiveWindow = 
                (_draftCfg.HideMainForm || _draftCfg.ClickThrough) && 
                (!_draftCfg.ShowTaskbar || _draftCfg.TaskbarClickThrough) &&
                _draftCfg.HideTrayIcon;

            if (noInteractiveWindow)
            {
                // 自动纠正：如果所有可交互入口都被封死（隐藏或穿透+隐藏托盘），强制显示托盘
                _draftCfg.HideTrayIcon = false;
                MessageBox.Show("为了防止所有可交互入口都被死锁（隐藏或穿透+隐藏托盘），已强制显示托盘图标。", "FanTemp", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            HardwareCalibration.Accept(_draftCfg, _cfg.DetectedLimits);
            var pending = _cfg.DeepClone();
            SettingsChanger.Merge(pending, _draftCfg);
            if (!pending.TrySave())
            {
                MessageBox.Show(this, LanguageManager.T("Fan.FailureSave"), "FanTemp", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SettingsChanger.Merge(_cfg, _draftCfg);
            bool autoStartChanged = oldAutoStart != _cfg.AutoStart;

            // 4. 应用副作用 (刷新界面)
            AppActions.ApplyAllSettings(_cfg, _mainForm, _ui, autoStartChanged);

            // 5. [Fix] Rebase Draft to match Live
            // 将 Live 环境中由插件生成的最新监控项同步回 Draft，并保留动态显示属性
            SettingsChanger.RebaseDraftMonitorItems(_cfg, _draftCfg);
            if (fansChanged) FanActions.Apply(_cfg);
            if (close)
            {
                DialogResult = DialogResult.OK;
                Close();
                return;
            }
            if (oldLanguage != _cfg.Language && IsHandleCreated)
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || !Visible) return;
                    string key = _currentKey;
                    SuspendLayout();
                    try
                    {
                        foreach (var page in _pages.Values) page.Dispose();
                        while (Controls.Count > 0) Controls[0].Dispose();
                        _currentKey = "";
                        InitializeComponent();
                        InitPages();
                        SwitchPage(key);
                    }
                    finally { ResumeLayout(true); }
                }));
            }
        }
    }
}
