using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class MissingIntervalDialog : Form
{
    private readonly SearchTextBox start=new SearchTextBox { Name="manualFrom", AccessibleName="区间起站", Dock=DockStyle.Fill };
    private readonly SearchTextBox end=new SearchTextBox { Name="manualTo", AccessibleName="区间到站", Dock=DockStyle.Fill };
    private readonly Label notice=new Label { Name="manualIntervalNotice", AutoSize=true, Dock=DockStyle.Fill };
    private readonly Dictionary<string,string> nodes;
    internal string From { get; private set; }
    internal string To { get; private set; }

    internal MissingIntervalDialog(Form owner,SmartRailGraph graph,MissingService train,string first,string last,
        IDictionary<string,ReachabilityLeg> existing)
    {
        Font=owner.Font; Text=train.Train+" · 新增经由";
        AutoScaleDimensions=new SizeF(96,96); AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent; ShowInTaskbar=false; MinimizeBox=false;
        ClientSize=new Size(650,320); MinimumSize=new Size(450,295);
        TimetableStyle.WindowChrome(this);
        var root=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=2, RowCount=5, Padding=new Padding(14), AutoScroll=true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<5;i++) root.RowStyles.Add(new RowStyle(i==3 ? SizeType.Percent : SizeType.AutoSize,i==3 ? 100 : 0));
        Controls.Add(root);
        var shortcuts=new ComboBox { Name="knownIntervals",DropDownStyle=ComboBoxStyle.DropDownList,
            AutoSize=true,Anchor=AnchorStyles.Left|AnchorStyles.Right,Margin=new Padding(3,3,3,7) };
        foreach(var pair in train.SupplementIntervals())
            shortcuts.Items.Add(new Pair {From=pair.Item1,To=pair.Item2,
                Via=train.IsFull(pair.Item1,pair.Item2) ? train.RequiredVia(pair.Item1,pair.Item2) : null});
        bool hasShortcuts=shortcuts.Items.Count>0;
        var label=Caption("站表区间"); label.Visible=shortcuts.Visible=hasShortcuts;
        root.Controls.Add(label,0,0);root.Controls.Add(shortcuts,1,0);
        TimetableStyle.Input(shortcuts);TimetableStyle.NativeCombo(shortcuts);
        root.Controls.Add(Caption("区间起站"),0,1);root.Controls.Add(start,1,1);
        root.Controls.Add(Caption("区间到站"),0,2);root.Controls.Add(end,1,2);
        root.Controls.Add(notice,0,3);root.SetColumnSpan(notice,2);
        notice.Margin=new Padding(2,8,2,4);
        notice.Text="请按列车运行方向填写区间，可输入部分站名选择客里表节点。";
        var actions=new FlowLayoutPanel {AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Right,Margin=Padding.Empty};
        var cancel=new Button {DialogResult=DialogResult.Cancel};
        var next=new Button {Name="chooseManualRoute"};
        TimetableForm.ConfigureButton(cancel,"取消",false); TimetableForm.ConfigureButton(next,"选择线路…",true);
        actions.Controls.Add(cancel);actions.Controls.Add(next);root.Controls.Add(actions,0,4);root.SetColumnSpan(actions,2);
        CancelButton=cancel; AcceptButton=next;
        nodes=graph.NodeCodes;
        var entries=nodes.Select(StationCatalog.GraphEntry).ToArray();
        foreach(var input in new[]{start,end})
        {
            input.SearchButton=next;
            input.Suggestions=new StationSuggestions(this,input,input,()=>true,text=>StationCatalog.MatchEntries(entries,text));
            TimetableStyle.Input(input);
        }
        shortcuts.SelectedIndexChanged+=(s,e)=>{
            var p=shortcuts.SelectedItem as Pair;
            if(p!=null) { start.Suggestions.Fill(StationCatalog.GraphLabel(p.From)); end.Suggestions.Fill(StationCatalog.GraphLabel(p.To)); }
        };
        if(first!=null && last!=null)
        {
            var known=shortcuts.Items.Cast<Pair>().FirstOrDefault(p=>(p.From==first && p.To==last)||(p.From==last && p.To==first));
            if(known!=null) shortcuts.SelectedItem=known;
            else { start.Suggestions.Fill(StationCatalog.GraphLabel(first)); end.Suggestions.Fill(StationCatalog.GraphLabel(last)); }
        }
        else if(hasShortcuts)
        {
            var added=existing.Where(p=>train.Owns(p.Key) && p.Value!=null).Select(p=>p.Value).ToArray();
            var remaining=train.UncoveredIntervals(added);
            shortcuts.SelectedItem=added.Length==0 ? shortcuts.Items[0] :
                shortcuts.Items.Cast<Pair>().FirstOrDefault(p=>remaining.Contains(Tuple.Create(p.From,p.To))) ?? shortcuts.Items[0];
        }
        else if(train.Calls.Length>0) start.Suggestions.Fill(train.Calls[0].Station);
        next.Click+=(s,e)=>Confirm();
        Load+=(s,e)=>{
            var area=Screen.FromControl(owner).WorkingArea;
            int width=Math.Max(MinimumSize.Width,Width-ClientSize.Width+root.Padding.Horizontal+
                root.GetColumnWidths()[0]+shortcuts.Margin.Horizontal+SystemInformation.VerticalScrollBarWidth+
                TextRenderer.MeasureText("全程　始发站 → 途经站 → 终到站",Font).Width+12);
            int textWidth=width-(Width-ClientSize.Width)-root.Padding.Horizontal-notice.Margin.Horizontal;
            int height=Height-ClientSize.Height+root.Padding.Vertical+root.GetRowHeights().Where((h,i)=>i!=3).Sum()
                +notice.Margin.Vertical+notice.GetPreferredSize(new Size(textWidth,0)).Height;
            MinimumSize=new Size(Math.Min(area.Width,width),Math.Min(area.Height,Math.Max(MinimumSize.Height,height)));
            Size=new Size(Math.Min(area.Width,Width),Math.Min(area.Height,Height));
        };
        TimetableStyle.Watch(this,()=>{BackColor=TimetableStyle.Paper;ForeColor=TimetableStyle.Ink;notice.ForeColor=TimetableStyle.Muted;});
    }

    private static Label Caption(string text) { return new Label {Text=text,AutoSize=true,Anchor=AnchorStyles.Left}; }
    private sealed class Pair
    {
        internal string From,To;
        internal string[] Via;
        public override string ToString()
        {
            return Via==null ? StationCatalog.GraphInterval(From,To) :
                "全程　"+String.Join(" → ",new[]{From}.Concat(Via).Concat(new[]{To}).Select(StationCatalog.GraphLabel));
        }
    }
    private string Resolve(string input)
    {
        string value=StationCatalog.GraphName(input,nodes.ContainsKey);
        if(nodes.ContainsKey(value)) return value;
        try {value=StationCatalog.NameFor(StationCatalog.Resolve(value));}
        catch(ArgumentException) {return null;}
        return nodes.ContainsKey(value) ? value : null;
    }
    private void Confirm()
    {
        From=Resolve(start.Text);To=Resolve(end.Text);
        if(From==null || To==null)
        {
            notice.Text=(From==null ? "起站" : "到站")+"需要填写当前客里表中的站名或节点。";
            (From==null ? start : end).Focus();return;
        }
        if(From==To) {notice.Text="区间起站和到站相同，请选择两个不同的节点。";end.Focus();return;}
        DialogResult=DialogResult.OK;
    }
}
