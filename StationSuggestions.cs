using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class StationSuggestions : IMessageFilter
{
    private readonly Form owner;
    private readonly SearchTextBox editor;
    private readonly Control anchor;
    private readonly Func<bool> stationMode;
    private readonly Func<string, StationCatalog.Entry[]> suggest;
    private readonly ListBox list = new ListBox { Visible = false, TabStop = false,
        Name = "stationCandidates", AccessibleName = "车站候选列表",
        IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
    private bool open, filling, edited;

    internal StationSuggestions(Form owner, SearchTextBox editor, Control anchor, Func<bool> stationMode,
        Func<string, StationCatalog.Entry[]> suggest = null)
    {
        this.owner = owner;
        this.editor = editor;
        this.anchor = anchor;
        this.stationMode = stationMode;
        this.suggest = suggest ?? StationCatalog.Suggest;
        TimetableStyle.Input(list);
        // Use the form's client area so the input field's clipping viewport cannot crop the list.
        owner.Controls.Add(list);
        editor.TextChanged += (s, e) => {
            if (filling) return;
            edited = true;
            RefreshItems();
        };
        editor.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) RefreshItems(); };
        editor.EnabledChanged += (s, e) => { if (!editor.Enabled) Hide(); };
        editor.Leave += (s, e) => {
            if (open && owner.IsHandleCreated && !owner.Disposing)
                owner.BeginInvoke((Action)(() => {
                    if (open && !editor.Focused && !list.Focused) Hide();
                }));
        };
        list.MouseClick += (s, e) => {
            if (e.Button == MouseButtons.Left) Pick(list.IndexFromPoint(e.Location));
        };
        list.KeyDown += (s, e) => {
            if (e.Modifiers == Keys.None && HandleKey(e.KeyCode)) {
                if (!open) editor.Focus();
                e.SuppressKeyPress = true;
            }
        };
        list.Leave += (s, e) => { if (!filling && !editor.Focused) Hide(); };
        owner.Deactivate += (s, e) => Hide();
        owner.Resize += (s, e) => Hide();
        owner.Disposed += (s, e) => Hide();
    }

    internal void RefreshItems(bool explicitOpen = false)
    {
        if (filling) return;
        if ((!edited && !explicitOpen) || !stationMode() || !editor.Enabled || !editor.Focused || editor.IsComposing) { Hide(); return; }
        var matches = suggest(editor.Text);
        if (matches.Length == 0) { Hide(); return; }

        list.BeginUpdate();
        try {
            list.Font = editor.Font;
            list.Items.Clear();
            list.Items.AddRange(matches);
            list.SelectedIndex = -1;
            list.TopIndex = 0;
        }
        finally { list.EndUpdate(); }

        Rectangle box = owner.RectangleToClient(anchor.RectangleToScreen(anchor.ClientRectangle));
        // ItemHeight returns a cached 13 pixels before the first native handle exists.
        // Asking for an actual item rectangle creates the handle with the current font.
        int row = list.GetItemRectangle(0).Height;
        int border = list.Height - list.ClientSize.Height;
        int below = owner.ClientSize.Height - box.Bottom;
        int height = Math.Min(8, matches.Length) * row + border;
        bool above = below < height && box.Top > below;
        int available = above ? box.Top : below;
        height = Math.Min(height, Math.Max(0, (available - border) / row) * row + border);
        if (height < row + border) { Hide(); return; }

        var longest = matches.OrderByDescending(s => s.ToString().Length).First();
        int width = Math.Max(box.Width, TextRenderer.MeasureText(longest.ToString(), editor.Font).Width
            + SystemInformation.VerticalScrollBarWidth + 12);
        width = Math.Min(width, owner.ClientSize.Width);
        list.SetBounds(Math.Max(0, Math.Min(box.Left, owner.ClientSize.Width - width)),
            above ? box.Top - height : box.Bottom, width, height);
        if (!open)
        {
            Application.AddMessageFilter(this);
            open = true;
        }
        list.Show();
        list.BringToFront();
    }

    internal bool HandleKey(Keys key)
    {
        if (!open && (key == Keys.Down || key == Keys.Up)) RefreshItems(true);
        if (!open) return false;
        switch (key)
        {
            case Keys.Escape:
                Hide(); return true;
            case Keys.Down:
                list.SelectedIndex = Math.Min(list.SelectedIndex + 1, list.Items.Count - 1); return true;
            case Keys.Up:
                list.SelectedIndex = list.SelectedIndex < 0 ? list.Items.Count - 1 : Math.Max(0, list.SelectedIndex - 1);
                return true;
            case Keys.Enter:
                if (list.SelectedIndex >= 0) { Pick(list.SelectedIndex); return true; }
                Hide();
                break;
        }
        return false;
    }

    private void Pick(int index)
    {
        if (!open || index < 0 || index >= list.Items.Count) return;
        var station = (StationCatalog.Entry)list.Items[index];
        Fill(station.DisplayName, true);
    }

    internal void Fill(string text, bool picked = false)
    {
        filling = true;
        edited = false;
        try
        {
            Hide();
            if (picked) editor.Focus();
            editor.Text = text;
            if (picked) editor.SelectionStart = editor.TextLength;
        }
        finally { filling = false; }
    }

    internal void Hide()
    {
        if (!open) return;
        open = false;
        Application.RemoveMessageFilter(this);
        if (!list.IsDisposed) list.Hide();
    }

    public bool PreFilterMessage(ref Message msg)
    {
        const int WmLButtonDown = 0x0201, WmRButtonDown = 0x0204, WmNcLButtonDown = 0x00A1;
        if ((msg.Msg == WmLButtonDown || msg.Msg == WmRButtonDown || msg.Msg == WmNcLButtonDown)
            && msg.HWnd != editor.Handle && msg.HWnd != list.Handle) Hide();
        return false;
    }
}
