using System;
using System.Drawing;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

internal static class ThemePreferences
{
    private const string FileName = "theme.txt";

    internal static TimetableTheme Load()
    {
        try
        {
            string path = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"列车时刻表查询-公开数据版"), FileName);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                if (stream.Length <= 32)
                {
                    switch (reader.ReadToEnd().Trim())
                    {
                        case "Sand": return TimetableTheme.Sand;
                        case "Night": return TimetableTheme.Night;
                    }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        return TimetableTheme.Jade;
    }

    internal static void Save(TimetableTheme theme)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"列车时刻表查询-公开数据版");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, FileName);
        string pending = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(pending, theme.ToString());
            // Serialize the final rename across running copies, including the first save.
            using (var identity = WindowsIdentity.GetCurrent())
            using (var gate = new Mutex(false, @"Local\RailTimetable.Period.Theme." + identity.User.Value))
            {
                try { if (!gate.WaitOne(3000)) throw new IOException("另一窗口正在保存主题。"); }
                catch (AbandonedMutexException) { }
                try
                {
                    if (File.Exists(target)) File.Replace(pending, target, null);
                    else File.Move(pending, target);
                }
                finally { gate.ReleaseMutex(); }
            }
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}

internal sealed class ThemeMenu : LinkLabel
{
    private readonly ContextMenuStrip choices = new ContextMenuStrip();

    internal ThemeMenu()
    {
        Text = "主题";
        AccessibleName = "选择主题";
        AutoSize = true;
        Anchor = AnchorStyles.Right;
        TextAlign = ContentAlignment.MiddleCenter;
        TabStop = true;
        ContextMenuStrip = choices;
        choices.AccessibleName = AccessibleName;
        choices.ShowCheckMargin = true;
        choices.ShowImageMargin = false;
        AddChoice("青黛", TimetableTheme.Jade);
        AddChoice("暖砂", TimetableTheme.Sand);
        AddChoice("夜间", TimetableTheme.Night);
        TimetableStyle.Link(this);
        TimetableStyle.Watch(this, delegate {
            choices.Renderer = SystemInformation.HighContrast
                ? (ToolStripRenderer)new ToolStripSystemRenderer()
                : new ThemeRenderer();
            choices.BackColor = SystemInformation.HighContrast ? Color.Empty : TimetableStyle.Paper;
            foreach (ToolStripMenuItem item in choices.Items)
            {
                item.ForeColor = SystemInformation.HighContrast ? Color.Empty : TimetableStyle.Ink;
                item.Checked = (TimetableTheme)item.Tag == TimetableStyle.Current;
                if (item.Checked) AccessibleDescription = "当前主题为" + item.Text;
            }
        });
    }

    private void AddChoice(string label, TimetableTheme theme)
    {
        var item = new ToolStripMenuItem(label) { Tag = theme };
        item.Click += delegate {
            try { TimetableStyle.SetTheme(theme); }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)) throw;
                MessageBox.Show(FindForm(), "主题已切换。本机偏好保存失败，下次打开时可重新选择。\r\n" + ex.Message,
                    "保存主题", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
        choices.Items.Add(item);
    }

    protected override void OnLinkClicked(LinkLabelLinkClickedEventArgs e)
    {
        base.OnLinkClicked(e);
        OpenChoices();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Down)
        {
            e.SuppressKeyPress = true;
            OpenChoices();
        }
        else base.OnKeyDown(e);
    }

    private void OpenChoices()
    {
        if (choices.Visible) return;
        choices.Font = Font;
        choices.Show(this, Point.Empty, ToolStripDropDownDirection.AboveRight);
        foreach (ToolStripMenuItem item in choices.Items)
            if (item.Checked) { item.Select(); break; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) choices.Dispose();
        base.Dispose(disposing);
    }

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return TimetableStyle.Paper; } }
        public override Color ImageMarginGradientBegin { get { return TimetableStyle.Paper; } }
        public override Color ImageMarginGradientMiddle { get { return TimetableStyle.Paper; } }
        public override Color ImageMarginGradientEnd { get { return TimetableStyle.Paper; } }
        public override Color MenuItemSelected { get { return TimetableStyle.Selected; } }
        public override Color MenuItemBorder { get { return TimetableStyle.Outline; } }
        public override Color MenuBorder { get { return TimetableStyle.Outline; } }
    }

    private sealed class ThemeRenderer : ToolStripProfessionalRenderer
    {
        internal ThemeRenderer() : base(new MenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle area = e.ImageRectangle;
            using (var tick = new Pen(TimetableStyle.Ink, Math.Max(1f, area.Height / 8f)))
            {
                e.Graphics.DrawLines(tick, new[] {
                    new Point(area.Left + area.Width / 6, area.Top + area.Height / 2),
                    new Point(area.Left + area.Width * 2 / 5, area.Top + area.Height * 3 / 4),
                    new Point(area.Left + area.Width * 5 / 6, area.Top + area.Height / 4)
                });
            }
        }
    }
}
