using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class ManualStopsDialog : Form
{
    private readonly StationCatalog.Entry[] stations;
    private readonly ManualStopPlan plan;
    private readonly HashSet<string> chosen;
    private readonly TextBox filter = new TextBox { Name="stopFilter", AccessibleName="站名或拼音",
        Anchor=AnchorStyles.Left|AnchorStyles.Right };
    private readonly CheckBox selectedOnly = new CheckBox { Name="selectedStopsOnly", Text="只看已选",
        AutoSize=true, Anchor=AnchorStyles.Left };
    private readonly CheckedListBox list = new CheckedListBox { Name="manualStops", AccessibleName="沿途停靠站",
        CheckOnClick=true, Dock=DockStyle.Fill, IntegralHeight=false, HorizontalScrollbar=true,
        BorderStyle=BorderStyle.FixedSingle, Margin=Padding.Empty };
    private readonly Label count = new Label { Name="stopCount", AutoSize=true, Anchor=AnchorStyles.Left };
    private readonly LinkLabel clear = Link("clearStops","清空勾选");
    private string[] visible;
    private bool refreshing;

    internal string[] SelectedStops { get { return plan.Stations.Where(chosen.Contains).ToArray(); } }

    internal ManualStopsDialog(Form owner, MissingService service, ManualStopPlan plan, string[] selected)
    {
        this.plan=plan;
        chosen=new HashSet<string>(selected ?? new string[0],StringComparer.Ordinal);
        chosen.IntersectWith(plan.Stations);
        stations=plan.Stations.Select(name=>StationCatalog.ForGraphNode(StationCatalog.Resolve(name))).ToArray();

        Text=service.Train+" · 确认停靠站";
        Font=owner.Font;
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;
        MinimizeBox=false;
        ShowInTaskbar=false;
        ClientSize=new Size(540,510);
        MinimumSize=new Size(460,380);
        TimetableStyle.WindowChrome(this);
        var root=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=5,
            Padding=new Padding(14), AutoScroll=true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<root.RowCount;i++)
            root.RowStyles.Add(i==2 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var hint=new Label { AutoSize=true, Dock=DockStyle.Fill, Margin=new Padding(0,0,0,8),
            Text="只勾选实际停靠的中间站，经过不停的站请留空。"+
                (plan.Automatic.Length==0 ? "" : "\r\n已自动计入起讫站　"+String.Join("、",plan.Automatic)) };
        root.Controls.Add(hint,0,0);

        var search=new TableLayoutPanel { AutoSize=true, Dock=DockStyle.Fill, ColumnCount=3, RowCount=1,
            Margin=new Padding(0,0,0,7) };
        search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        search.Controls.Add(new Label { Text="站名 / 拼音", Anchor=AnchorStyles.Left, AutoSize=true },0,0);
        search.Controls.Add(filter,1,0);
        search.Controls.Add(selectedOnly,2,0);
        root.Controls.Add(search,0,1);
        root.Controls.Add(list,0,2);
        TimetableStyle.Input(filter);
        TimetableStyle.Input(list);

        var tools=new TableLayoutPanel { AutoSize=true, Dock=DockStyle.Fill, ColumnCount=4, RowCount=1,
            Margin=new Padding(0,6,0,8) };
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<3;i++)tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var first=Link("firstStop","到开头");
        var last=Link("lastStop","到末尾");
        tools.Controls.Add(count,0,0);
        tools.Controls.Add(first,1,0);
        tools.Controls.Add(last,2,0);
        tools.Controls.Add(clear,3,0);
        root.Controls.Add(tools,0,3);
        var buttons=new FlowLayoutPanel { Anchor=AnchorStyles.Right, AutoSize=true, WrapContents=false,
            Margin=Padding.Empty };
        var cancel=new Button { DialogResult=DialogResult.Cancel };
        var save=new Button { Name="confirmStops", DialogResult=DialogResult.OK };
        TimetableForm.ConfigureButton(cancel,"取消",false);
        TimetableForm.ConfigureButton(save,"确认停站",true);
        buttons.Controls.AddRange(new Control[]{cancel,save});
        root.Controls.Add(buttons,0,4);
        CancelButton=cancel;
        AcceptButton=save;
        first.LinkClicked+=(s,e)=>Jump(0);
        last.LinkClicked+=(s,e)=>Jump(list.Items.Count-1);
        clear.LinkClicked+=(s,e)=>{ chosen.Clear(); Reload(); };
        filter.TextChanged+=(s,e)=>Reload();
        selectedOnly.CheckedChanged+=(s,e)=>Reload();
        list.ItemCheck+=CheckStation;
        TimetableStyle.Watch(this,delegate {
            BackColor=TimetableStyle.Paper; ForeColor=TimetableStyle.Ink;
            hint.ForeColor=TimetableStyle.Muted;
        });
        Reload();
    }

    private static LinkLabel Link(string name,string text)
    {
        var link=new LinkLabel { Name=name, Text=text, AutoSize=true, Anchor=AnchorStyles.Right };
        TimetableStyle.Link(link);
        return link;
    }

    private void Jump(int index)
    {
        if(list.Items.Count==0)return;
        list.Focus();
        list.SelectedIndex=index;
        list.TopIndex=index;
    }

    private void Reload()
    {
        var matches=String.IsNullOrWhiteSpace(filter.Text) ? null :
            new HashSet<string>(StationCatalog.MatchEntries(stations,filter.Text).Select(s=>s.Name),StringComparer.Ordinal);
        visible=plan.Stations.Where(n=>(matches==null || matches.Contains(n)) &&
            (!selectedOnly.Checked || chosen.Contains(n))).ToArray();
        refreshing=true;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach(string name in visible)list.Items.Add(name+"　　"+plan.Direction(name),chosen.Contains(name));
        }
        finally { list.EndUpdate(); refreshing=false; }
        UpdateCount();
    }

    private void CheckStation(object sender,ItemCheckEventArgs e)
    {
        if(refreshing)return;
        string station=visible[e.Index];
        if(e.NewValue==CheckState.Checked)chosen.Add(station);
        else chosen.Remove(station);
        UpdateCount();
        // The native list applies e.NewValue after this event returns.
        if(selectedOnly.Checked && !chosen.Contains(station) && IsHandleCreated)
            BeginInvoke(new Action(()=>{ if(!IsDisposed && !Disposing)Reload(); }));
    }

    private void UpdateCount()
    {
        count.Text=(visible.Length==0 ? "无匹配站　" : "")+"已勾选 "+chosen.Count+" 站";
        clear.Enabled=chosen.Count>0;
    }
}
