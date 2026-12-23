using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Rla.RlpImporter
{
    internal sealed class ImportForm : Form
    {
        private static readonly Color Navy = Color.FromArgb(11, 21, 35);
        private static readonly Color Card = Color.FromArgb(22, 38, 56);
        private static readonly Color Edge = Color.FromArgb(47, 68, 89);
        private static readonly Color Ink = Color.FromArgb(237, 245, 253);
        private static readonly Color Muted = Color.FromArgb(163, 185, 207);
        private static readonly Color Mint = Color.FromArgb(103, 232, 197);
        private static readonly Color Amber = Color.FromArgb(255, 208, 130);

        private readonly PortablePreset preset;
        private readonly ToolTip tips = new ToolTip();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Panel page = new Panel(), grid = new Panel(), launcher = new Panel();
        private readonly Label connection, hint, heading, instructions;
        private readonly TextBox nameBox, pathBox;
        private readonly ComboBox paths;
        private readonly Button retry, close, import, browse, launch;
        private readonly SlotButton[] cells = new SlotButton[16];
        private SlotList current;
        private Slot selected;
        private bool detecting, writing, finished;
        private string startedPath;

        internal ImportForm(PortablePreset preset)
        {
            this.preset = preset;
            SuspendLayout();
            Text = "RLA  ·  导入 EQ 到 RLPlayer";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Microsoft YaHei UI", 10);
            BackColor = Navy;
            ForeColor = Ink;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScroll = true;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = page.Size = new Size(688, 562);
            Controls.Add(page);

            Label title = Caption(page, "导入 EQ 到 RLPlayer", 24, 15, 346, 36, Ink);
            title.Font = new Font(Font.FontFamily, 16, FontStyle.Bold);
            connection = Caption(page, "正在连接本机播放器…", 370, 18, 294, 30, Mint);
            connection.TextAlign = ContentAlignment.MiddleRight;
            Caption(page, "RLA    /    " + preset.EnabledCount + " 段 EQ 已启用     ·     前置增益 " +
                preset.PreampDb.ToString("+0.0;-0.0;0.0") + " dB", 24, 53, 640, 26, Muted);
            Caption(page, "预设名称", 24, 92, 84, 30, Ink);
            var field = Add(page, new Panel { BackColor = Card }, 110, 88, 554, 38);
            nameBox = Add(field, new TextBox {
                AccessibleName = "预设名称", BackColor = Card, ForeColor = Ink,
                MaxLength = 64, BorderStyle = BorderStyle.None, Text = preset.Name
            }, 10, 9, 534, 23);
            nameBox.TextChanged += (s, e) => { if (current != null && !writing) UpdateChoice(); };

            heading = Caption(page, "正在读取 EQ 槽位…", 24, 139, 640, 30, Ink);
            Add(page, grid, 24, 176, 640, 264);
            grid.Visible = false;
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = Add(grid, new SlotButton(), i % 4 * 162, i / 4 * 68, 154, 60);
                cell.Click += (s, e) => { selected = cell.Value; UpdateChoice(); };
                cells[i] = cell;
            }

            Add(page, launcher, 24, 176, 640, 264);
            launcher.Visible = false;
            launcher.BackColor = Card;
            instructions = Caption(launcher, "", 18, 10, 604, 52, Ink);
            paths = Add(launcher, new ComboBox {
                DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "播放器位置",
                FlatStyle = FlatStyle.Flat, BackColor = Navy, ForeColor = Ink
            }, 20, 73, 600, 30);
            pathBox = Add(launcher, new TextBox {
                ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Muted,
                AccessibleName = "完整启动路径"
            }, 20, 116, 600, 70);
            paths.SelectedIndexChanged += (s, e) => {
                pathBox.Text = paths.SelectedItem as string ?? "";
                launch.Enabled = CanStart();
            };
            browse = ActionButton(launcher, "手动选择 RLPlayer.exe", 20, 205, 214);
            browse.Click += (s, e) => BrowsePlayer();
            launch = ActionButton(launcher, "启动并连接", 452, 205, 168, true);
            launch.Click += async (s, e) => { if (CanStart()) await DetectAsync(pathBox.Text); };

            hint = Caption(page, "", 24, 446, 640, 52, Muted);
            retry = ActionButton(page, "重新检测", 24, 504, 120);
            retry.Click += async (s, e) => await DetectAsync();
            close = ActionButton(page, "关闭", 390, 504, 98);
            close.Click += (s, e) => Close();
            CancelButton = close;
            import = ActionButton(page, "导入 EQ", 500, 504, 164, true);
            import.Enabled = false;
            import.Click += async (s, e) => await SaveAsync();
            ResumeLayout(true);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var area = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(area.Width, Width + (Height > area.Height ? SystemInformation.VerticalScrollBarWidth : 0));
            int h = Math.Min(area.Height, Height + (Width > area.Width ? SystemInformation.HorizontalScrollBarHeight : 0));
            Bounds = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (current == null && !IsDisposed) await DetectAsync();
        }

        private static T Add<T>(Control parent, T child, int x, int y, int w, int h) where T : Control
        {
            child.SetBounds(x, y, w, h);
            parent.Controls.Add(child);
            return child;
        }

        private static Label Caption(Control parent, string text, int x, int y, int w, int h, Color color)
        {
            return Add(parent, new Label { Text = text, ForeColor = color, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false }, x, y, w, h);
        }

        private static Button ActionButton(Control parent, string text, int x, int y, int width, bool primary = false)
        {
            var button = Add(parent, new Button {
                Text = text, FlatStyle = FlatStyle.Flat, BackColor = primary ? Mint : Card,
                ForeColor = primary ? Navy : Ink, Cursor = Cursors.Hand
            }, x, y, width, 38);
            button.FlatAppearance.BorderColor = primary ? Mint : Edge;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.Aquamarine : Edge;
            return button;
        }

        private void Notice(string text, Color color)
        {
            hint.Text = text;
            hint.ForeColor = color;
            tips.SetToolTip(hint, text);
        }

        private async Task DetectAsync(string start = null)
        {
            if (detecting || writing || finished || IsDisposed) return;
            detecting = true;
            var ct = lifetime.Token;
            current = null;
            selected = null;
            retry.Enabled = import.Enabled = grid.Visible = launcher.Visible = false;
            import.Visible = false;
            connection.Text = "正在连接…";
            heading.Text = "正在读取本机 RLPlayer 的 EQ 槽位…";
            Notice("连接后可选择一个槽位。当前 A–D 配置组不会改变。", Muted);
            try
            {
                if (start != null)
                {
                    // 用户可能已在选择路径期间自行打开播放器。
                    try
                    {
                        var running = await LocalRlp.DetectAsync(ct);
                        ct.ThrowIfCancellationRequested();
                        ShowSlots(running);
                        return;
                    }
                    catch (RlpNotRunningException) { ct.ThrowIfCancellationRequested(); }
                    try { PlayerLocator.Start(start); }
                    catch (Exception ex)
                    {
                        launcher.Visible = true;
                        connection.Text = "启动失败";
                        heading.Text = "请检查播放器路径，或手动打开播放器后重新检测。";
                        Notice(ex.Message, Amber);
                        return;
                    }
                    startedPath = start;
                    heading.Text = "已请求启动 RLPlayer，正在等待播放器就绪…";
                    Notice("若出现系统提示，请核对程序路径。无需重复启动。", Muted);
                }
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    try
                    {
                        var list = await LocalRlp.DetectAsync(ct);
                        ct.ThrowIfCancellationRequested();
                        ShowSlots(list);
                        return;
                    }
                    catch (RlpNotRunningException)
                    {
                        if (start == null || wait.Elapsed.TotalSeconds >= 25) break;
                        await Task.Delay(750, ct);
                    }
                }
                ct.ThrowIfCancellationRequested();
                connection.Text = "尚未连接";
                if (startedPath != null)
                {
                    heading.Text = "播放器尚未就绪，请在它打开后点「重新检测」。";
                    Notice("已请求启动 " + startedPath, Amber);
                    startedPath = null;
                    return;
                }

                heading.Text = "正在查找本机的 RLPlayer.exe…";
                Notice("也可以自行打开播放器，随后点「重新检测」。", Muted);
                List<string> found;
                try { found = await PlayerLocator.FindAsync(ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    found = new List<string>();
                    Notice("自动查找失败，可手动选择播放器。" + ex.Message, Amber);
                }
                ct.ThrowIfCancellationRequested();
                paths.Items.Clear();
                foreach (var path in found) paths.Items.Add(path);
                if (paths.Items.Count > 0) paths.SelectedIndex = 0;
                ShowLauncher();
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                connection.Text = "无法读取 EQ";
                heading.Text = "请检查 RLPlayer 是否已启动并支持单独保存 EQ，然后重新检测。";
                Notice(ex.Message, Amber);
            }
            finally
            {
                detecting = false;
                if (!ct.IsCancellationRequested) retry.Enabled = true;
            }
        }

        private void ShowLauncher()
        {
            heading.Text = "未连接到 RLPlayer";
            instructions.Text = paths.Items.Count == 0
                ? "未找到 RLPlayer 3.6.24 或更新版本。请手动选择 RLPlayer.exe，或自行打开播放器后重新检测。"
                : "找到 " + paths.Items.Count + " 个播放器位置。请确认下方路径可信，再点「启动并连接」。";
            paths.Enabled = paths.Items.Count > 0;
            launch.Enabled = CanStart();
            launcher.Visible = true;
        }

        private bool CanStart()
        {
            return startedPath == null && paths.SelectedIndex >= 0 && pathBox.Text.Length > 0;
        }

        private void BrowsePlayer()
        {
            using (var dialog = new OpenFileDialog {
                Title = "选择本机的 RLPlayer.exe", Filter = "RLPlayer 播放器|RLPlayer.exe",
                CheckFileExists = true, RestoreDirectory = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!string.Equals(Path.GetFileName(dialog.FileName), "RLPlayer.exe", StringComparison.OrdinalIgnoreCase))
                {
                    Notice("请选中名为 RLPlayer.exe 的播放器程序。", Amber);
                    return;
                }
                int index = paths.Items.IndexOf(dialog.FileName);
                paths.SelectedIndex = index < 0 ? paths.Items.Add(dialog.FileName) : index;
                ShowLauncher();
                Notice("请确认这是你安装的 RLPlayer。", Muted);
            }
        }

        internal void ShowSlots(SlotList list)
        {
            if (list == null || list.Slots == null || list.Slots.Count != cells.Length)
                throw new InvalidOperationException("播放器未返回完整的 16 个 EQ 槽位，请重新检测。");
            current = list;
            selected = list.Slots.FirstOrDefault(slot => slot.Empty);
            connection.Text = "已连接   ·   RLPlayer " + list.Version;
            heading.Text = "选择 EQ 槽位     /     " + list.Slots.Count(slot => slot.Empty) + " 个空位";
            launcher.Visible = false;
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = cells[i];
                cell.Value = list.Slots[i];
                cell.AccessibleName = "槽位 " + Number(cell.Value) + "，" + Description(cell.Value);
                tips.SetToolTip(cell, cell.AccessibleName);
            }
            grid.Visible = import.Visible = true;
            UpdateChoice();
        }

        private static string Number(Slot slot) { return slot.Id.PadLeft(2, '0'); }
        private static string Description(Slot slot)
        {
            return slot.Empty ? "空位" : (string.IsNullOrWhiteSpace(slot.Name) ? "未命名预设" : slot.Name);
        }

        private void UpdateChoice()
        {
            foreach (var cell in cells)
            {
                cell.Chosen = cell.Value == selected;
                cell.Invalidate();
            }
            string error = NameError();
            import.Enabled = selected != null && error == null;
            import.Text = selected == null ? "导入 EQ" : "导入到 " + Number(selected) + " 号";
            if (error != null) Notice(error, Amber);
            else if (selected == null) Notice("16 个槽位均已使用。请选择要替换的预设，写入前会再次确认。", Amber);
            else if (!selected.Empty) Notice("将替换 " + Number(selected) + " 号的「" + Description(selected) + "」。写入前会再次确认。", Amber);
            else Notice("仅写入所选空位，其他槽位和当前 A–D 配置组保持不变。", Muted);
        }

        private string NameError()
        {
            string name = nameBox.Text;
            if (string.IsNullOrWhiteSpace(name)) return "请填写预设名称。";
            if (name.Any(char.IsControl)) return "名称中不能包含换行、制表符等控制字符。";
            if (name.Length > 64 || System.Text.Encoding.UTF8.GetByteCount(name.Trim()) > 140)
                return "名称太长，请缩短至 64 个字符以内（纯中文最多 46 个汉字）。";
            return null;
        }

        private async Task SaveAsync()
        {
            if (finished) { Close(); return; }
            if (writing || detecting || current == null || selected == null) return;
            string name = nameBox.Text.Trim();
            if (NameError() != null) return;
            string number = Number(selected);
            if (!selected.Empty && MessageBox.Show(this,
                "要用「" + name + "」替换 " + number + " 号的「" + Description(selected) +
                "」吗？\r\n\r\n原预设会被覆盖，无法在这里撤销。其他槽位和 A–D 配置组保持不变。",
                "确认覆盖 EQ 预设", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            writing = true;
            nameBox.ReadOnly = true;
            grid.Enabled = retry.Enabled = import.Enabled = close.Enabled = false;
            Notice("正在写入并核对 " + number + " 号槽位，请稍候…", Mint);
            var ct = lifetime.Token;
            try
            {
                await LocalRlp.StoreAsync(current, selected, name, preset.PeqJson, ct);
                if (ct.IsCancellationRequested) return;
                finished = true;
                close.Visible = retry.Visible = false;
                var savedCell = cells.First(c => c.Value == selected);
                savedCell.SavedName = name;
                savedCell.AccessibleName = number + " 号已导入「" + name + "」";
                tips.SetToolTip(savedCell, savedCell.AccessibleName);
                savedCell.Invalidate();
                heading.Text = "已导入并核对 " + number + " 号槽位";
                Notice("在 RLPlayer 的 EQ 列表中选择 " + number + " 号即可加载。A–D 配置组未改动。", Mint);
                nameBox.Text = name;
                import.Text = "完成";
                import.Enabled = true;
                AcceptButton = CancelButton = import;
                import.Focus();
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                current = null;
                grid.Visible = import.Visible = false;
                nameBox.ReadOnly = false;
                retry.Enabled = grid.Enabled = close.Enabled = true;
                heading.Text = "未能确认导入结果。请重新检测，核对槽位后再试。";
                Notice(ex.Message, Amber);
            }
            finally { writing = false; }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (writing && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            if (!e.Cancel) lifetime.Cancel();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                lifetime.Cancel();
                lifetime.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class SlotButton : Button
        {
            internal Slot Value;
            internal bool Chosen;
            internal string SavedName;
            private bool hover;

            internal SlotButton()
            {
                Cursor = Cursors.Hand;
                FlatStyle = FlatStyle.Flat;
                DoubleBuffered = true;
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Value == null) return;
                var g = e.Graphics;
                g.Clear(Chosen ? Color.FromArgb(17, 62, 65) : hover && Enabled ? Edge : Card);
                int pad = Width / 13;
                using (var pen = new Pen(Chosen ? Mint : Edge, Chosen ? 2 : 1))
                    g.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
                const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
                var upper = new Rectangle(pad, 2, Width - 2 * pad, Height / 2);
                TextRenderer.DrawText(g, Number(Value), Font, upper, Chosen ? Mint : Muted, flags);
                if (Chosen) TextRenderer.DrawText(g, SavedName == null ? "已选" : "已导入", Font, upper, Mint, flags | TextFormatFlags.Right);
                var lower = new Rectangle(pad, Height / 2 - 2, upper.Width, Height / 2);
                TextRenderer.DrawText(g, SavedName ?? Description(Value), Font, lower, Value.Empty && SavedName == null ? Muted : Ink, flags);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), Ink, Navy);
            }
        }
    }
}
